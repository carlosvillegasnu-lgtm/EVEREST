"""More physics for the «Estudio» node (tramo 5): harmonic response, random vibration, linear buckling, steady and
transient heat conduction, and thermo-mechanical stress. Same model, conditions and solver sheet as the static study.

Units: mm, N, MPa, s; temperatures in °C; heat in W; conductivity in W/(mm·K); heat transfer coefficient in W/(mm²·K);
ρ·cp in J/(mm³·K); accelerations of PSDs in g²/Hz.
"""
import time

import numpy as np
import scipy.sparse as sp
import scipy.sparse.linalg as spla
import meshio
from skfem import (ElementTetP2, ElementHex1, Basis, FacetBasis, Functional, LinearForm, BilinearForm, asm)
from skfem.helpers import dot, grad
from skfem.models.elasticity import lame_parameters, linear_stress, sym_grad

from . import fastasm, solvers
from .fea import _surface, _cells, _vm, _shift_invert
from .io import write_field
from .study import Model, _support_dofs, _load_vector, _factor, stress_fields, _vertex_vectors, G
from .trace import span, traced

LIB = "NumPy/SciPy (código EVEREST en Python)"
VM = np.array([[1, -.5, -.5, 0, 0, 0], [-.5, 1, -.5, 0, 0, 0], [-.5, -.5, 1, 0, 0, 0],
               [0, 0, 0, 3, 0, 0], [0, 0, 0, 0, 3, 0], [0, 0, 0, 0, 0, 3]])


# ---------------------------------------------------------------- helpers

def _write(args, m, fields):
    with span("meshio", "escribir resultados"):
        meshio.write(args["vtu"], meshio.Mesh(m.mesh.p.T, _cells(m.mesh), point_data={k: np.asarray(v) for k, v in fields.items()}))
    write_field(args["field"], m.mesh.p.T, _surface(m.mesh), fields)


def _corner_average(m, per_elem_corner):
    """(nel, ncorner, k) values at element corners → nodal average (nn, k)."""
    nn = m.mesh.p.shape[1]
    k = per_elem_corner.shape[-1]
    acc = np.zeros((nn, k)); cnt = np.zeros(nn)
    for c in range(m.mesh.t.shape[0]):
        np.add.at(acc, m.mesh.t[c], per_elem_corner[:, c, :])
        np.add.at(cnt, m.mesh.t[c], 1)
    return acc / np.maximum(cnt, 1)[:, None]


@traced(LIB, "componentes de tensión en los nodos")
def stress_components(m, u, lam, mu, dT=None, alpha=0.0):
    """Nodal stress components (nn, 6): xx, yy, zz, xy, yz, zx. With dT (temperature rise at the element corners,
    shape (nel, ncorner)) the thermal strain α·ΔT is taken out first."""
    corners = m.mesh.elem.refdom.p
    cb = Basis(m.mesh, m.basis.elem, quadrature=(corners, np.ones(corners.shape[1])))
    s = linear_stress(lam, mu)(sym_grad(cb.interpolate(u)))  # (3,3,nel,nc)
    if m.scale is not None:
        s = s * m.scale[None, None, :, None]
    if dT is not None:
        th = (3 * lam + 2 * mu) * alpha * dT
        if m.scale is not None:
            th = th * m.scale[:, None]
        for i in range(3):
            s[i, i] = s[i, i] - th
    comp = np.stack([s[0, 0], s[1, 1], s[2, 2], s[0, 1], s[1, 2], s[2, 0]], axis=-1)  # (nel, nc, 6)
    return _corner_average(m, comp)


def vm_of(S):
    """Von Mises of stress components (…, 6)."""
    return np.sqrt(np.maximum(np.einsum("...i,ij,...j->...", S, VM, S), 0))


def _held_modes(m, K, M, sup, n):
    """Lowest n modes of the held part, mass-normalised, as full vectors."""
    D = _support_dofs(m, sup)
    free = np.setdiff1d(np.arange(m.basis.N), D)
    Kc, Mc = K[free][:, free].tocsr(), M[free][:, free].tocsr()
    with span("SciPy ARPACK", f"{n} modos para la superposición modal"):
        vals, vecs = _shift_invert(Kc, Mc, n)
    o = np.argsort(vals)
    vals, vecs = vals[o], vecs[:, o]
    Phi = np.zeros((m.basis.N, len(vals)))
    Phi[free] = vecs
    # mass-normalise: φᵀ M φ = 1
    Phi /= np.sqrt(np.einsum("ij,ij->j", Phi, M @ Phi))[None, :]
    return np.sqrt(np.maximum(vals, 0)), Phi, D


def _modal_shapes(m, Phi, lam, mu):
    """Vertex displacements (nn, 3, nm) and nodal stress components (nn, 6, nm) of each mode."""
    U = np.stack([_vertex_vectors(m.basis, Phi[:, i]) for i in range(Phi.shape[1])], axis=-1)
    S = np.stack([stress_components(m, Phi[:, i], lam, mu) for i in range(Phi.shape[1])], axis=-1)
    return U, S


def _sweep(wn, f0, f1, n):
    """Frequencies for a sweep: log spaced, plus points packed around each resonance inside the range."""
    f = list(np.geomspace(max(f0, 1e-3), f1, n))
    for w in wn:
        fr = w / (2 * np.pi)
        if f0 <= fr <= f1:
            f += list(fr * (1 + np.linspace(-0.08, 0.08, 41)))
    f = np.unique(np.clip(f, f0, f1))
    return f


def _psd_table(text_or_list):
    """PSD as [[Hz, g²/Hz], …] (text «20 0.01; 150 0.04; 2000 0.04» accepted)."""
    if isinstance(text_or_list, str):
        rows = [r.replace(",", " ").split() for r in text_or_list.replace("\n", ";").split(";") if r.strip()]
        tab = [[float(a), float(b)] for a, b in rows]
    else:
        tab = [[float(a), float(b)] for a, b in text_or_list]
    tab = np.array(sorted(tab))
    if len(tab) < 2 or np.any(tab[:, 0] <= 0) or np.any(tab[:, 1] <= 0):
        raise ValueError("La PSD necesita al menos dos puntos «frecuencia densidad» positivos (Hz y g²/Hz)")
    return tab


def _psd_at(tab, f):
    """Straight lines in log-log between the points (how PSDs are specified); zero outside."""
    lf, ls = np.log(tab[:, 0]), np.log(tab[:, 1])
    out = np.exp(np.interp(np.log(np.maximum(f, 1e-12)), lf, ls))
    out[(f < tab[0, 0]) | (f > tab[-1, 0])] = 0
    return out


def _grms(tab):
    f = np.geomspace(tab[0, 0], tab[-1, 0], 4000)
    return float(np.sqrt(np.trapezoid(_psd_at(tab, f), f)))


def _structural(args):
    m = Model(args["mesh"], 1.0, args.get("material_field"))
    E, nu, rho = args["E"], args["nu"], args["rho"]
    lam, mu = lame_parameters(E, nu)
    with span("EVEREST ensamblado rápido", "rigidez"):
        K = fastasm.stiffness(m.basis, lam, mu, m.scale)
    return m, lam, mu, K, rho


def _case_conditions(args, case_index=0):
    conds = {c["id"]: c for c in args["conditions"]}
    case = args["cases"][case_index]
    act = [conds[i] for i in case["conditions"] if i in conds]
    return case, act


# ---------------------------------------------------------------- harmonic response

def harmonic(args):
    """Steady response to a sinusoidal excitation swept in frequency (modal superposition, modal damping ζ). The loads of
    the first case are the amplitudes: forces, pressures, and accelerations (gravity = base excitation of the supports)."""
    t0 = time.time()
    m, lam, mu, K, rho = _structural(args)
    M = fastasm.mass(m.basis, rho, m.scale)
    case, act = _case_conditions(args)
    sup = [c for c in act if c["kind"] in ("fijo", "rodillo")]
    loads = [c for c in act if c["kind"] in ("fuerza", "presion", "gravedad")]
    if not sup or not loads:
        raise ValueError("La respuesta armónica necesita apoyos y una excitación (fuerza, presión o aceleración de la base)")
    nm = int(args.get("modes", 10))
    wn, Phi, D = _held_modes(m, K, M, sup, nm)
    F = _load_vector(m, loads, rho)
    Gm = Phi.T @ F                                   # modal forces
    zeta = float(args.get("damping", 0.02))
    f = _sweep(wn, float(args["f_min"]), float(args["f_max"]), int(args.get("n_freq", 200)))
    w = 2 * np.pi * f
    Hm = 1.0 / (wn[None, :] ** 2 - w[:, None] ** 2 + 2j * zeta * wn[None, :] * w[:, None])  # (nf, nm)
    Q = Hm * Gm[None, :]
    U, S = _modal_shapes(m, Phi, lam, mu)
    with span(LIB, "barrido en frecuencia"):
        u_f = np.einsum("ncm,fm->fnc", U, Q)          # (nf, nn, 3) complex
        umag = np.sqrt((np.abs(u_f) ** 2).sum(-1))    # amplitude at each node
        s_f = np.einsum("nkm,fm->fnk", S, Q)          # (nf, nn, 6)
        vm_f = np.sqrt(np.maximum(np.einsum("fni,ij,fnj->fn", s_f.conj(), VM, s_f).real, 0))
    curve = [{"f": float(f[i]), "max_displacement_mm": float(umag[i].max()), "max_von_mises_mpa": float(vm_f[i].max())} for i in range(len(f))]
    # fields at the strongest peaks (up to three)
    peaks = []
    md = umag.max(1)
    for i in range(1, len(f) - 1):
        if md[i] >= md[i - 1] and md[i] >= md[i + 1]:
            peaks.append(i)
    if not peaks:
        peaks = [int(np.argmax(md))]
    peaks = sorted(peaks, key=lambda i: -md[i])[:3]
    fields, cases = {}, []
    yield_ = float(args.get("yield", 0) or 0)
    for i in sorted(peaks):
        name = f"{f[i]:.1f} Hz"
        # the real deflection at the phase of the largest amplitude
        k = int(np.argmax(umag[i]))
        ph = np.angle(u_f[i, k][np.argmax(np.abs(u_f[i, k]))])
        fields[f"u@{name}"] = (u_f[i] * np.exp(-1j * ph)).real
        fields[f"desplazamiento@{name}"] = umag[i]
        fields[f"von_mises@{name}"] = vm_f[i]
        cases.append({"name": name, "frequency_hz": float(f[i]), "max_displacement_mm": float(umag[i].max()),
                      "max_von_mises_mpa": float(vm_f[i].max()),
                      "safety_factor": float(yield_ / vm_f[i].max()) if yield_ > 0 and vm_f[i].max() > 0 else None})
    top = max(peaks, key=lambda i: md[i])
    fields["desplazamiento"] = umag[top]; fields["von_mises"] = vm_f[top]
    fields["u"] = fields[f"u@{f[top]:.1f} Hz"]
    _write(args, m, fields)
    info = m.info()
    info.update({"solver": "Superposición modal (ARPACK + " + (solvers.LIB if solvers.use_pardiso(K.shape[0]) else "SuperLU") + f"), {len(wn)} modos, ζ = {zeta:g}",
                 "total_ms": (time.time() - t0) * 1000, "modes_used": len(wn), "highest_mode_hz": float(wn[-1] / 2 / np.pi)})
    warn = []
    if wn[-1] / 2 / np.pi < float(args["f_max"]) * 1.5:
        warn.append(f"Los {len(wn)} modos llegan a {wn[-1] / 2 / np.pi:.0f} Hz: para un barrido hasta {args['f_max']} Hz conviene "
                    "incluir modos hasta 1,5 veces esa frecuencia (sube el número de modos)")
    return {"curve": curve, "cases": cases, "modes": [{"mode": i + 1, "frequency_hz": float(wn[i] / 2 / np.pi)} for i in range(len(wn))],
            "peak": cases[[c["name"] for c in cases].index(f"{f[top]:.1f} Hz")], "warnings": warn, "solver_card": info}


# ---------------------------------------------------------------- random vibration

def random_vibration(args):
    """Response to a base acceleration PSD along a direction (modal superposition, complete quadratic combination of
    the modes). Gives RMS (1σ) and 3σ displacement and von Mises; von Mises RMS is the root of the mean square of the
    von Mises quadratic form, which accounts for every stress component and their correlation."""
    t0 = time.time()
    m, lam, mu, K, rho = _structural(args)
    M = fastasm.mass(m.basis, rho, m.scale)
    case, act = _case_conditions(args)
    sup = [c for c in act if c["kind"] in ("fijo", "rodillo")]
    if not sup:
        raise ValueError("La vibración aleatoria necesita apoyos: es la base que vibra")
    dirs = [c for c in act if c["kind"] == "gravedad"]
    d = np.asarray(dirs[0]["vector"] if dirs else args.get("direction", [0, 0, 1]), dtype=float)
    if np.linalg.norm(d) == 0:
        raise ValueError("La dirección de la vibración es nula")
    d = d / np.linalg.norm(d)
    tab = _psd_table(args["psd"])
    nm = int(args.get("modes", 10))
    wn, Phi, D = _held_modes(m, K, M, sup, nm)
    # inertial load of 1 g of base acceleration along d (relative coordinates: the supports move with the base)
    r = np.zeros(m.basis.N)
    for k, idx in enumerate(m.basis.split_indices()):
        r[idx] = d[k]
    F1 = M @ r * G
    Gm = Phi.T @ F1
    zeta = float(args.get("damping", 0.02))
    f = np.unique(np.concatenate([np.geomspace(tab[0, 0], tab[-1, 0], 3000), _sweep(wn, tab[0, 0], tab[-1, 0], 10)]))
    Sg = _psd_at(tab, f)
    w = 2 * np.pi * f
    H = Gm[None, :] / (wn[None, :] ** 2 - w[:, None] ** 2 + 2j * zeta * wn[None, :] * w[:, None])  # (nf, nm)
    with span(LIB, "covarianza modal (combinación cuadrática completa)"):
        C = np.trapezoid((H[:, :, None] * H.conj()[:, None, :]) * Sg[:, None, None], f, axis=0).real  # (nm, nm)
    U, S = _modal_shapes(m, Phi, lam, mu)
    with span(LIB, "respuesta RMS en cada nodo"):
        u_ms = np.einsum("ncm,mk,nck->n", U, C, U)
        s_ms = np.einsum("nim,ij,njk,mk->n", S, VM, S, C)
    u_rms, vm_rms = np.sqrt(np.maximum(u_ms, 0)), np.sqrt(np.maximum(s_ms, 0))
    # an indicative deformed shape: the first mode scaled to the RMS
    yield_ = float(args.get("yield", 0) or 0)
    fields = {"desplazamiento_rms": u_rms, "von_mises_rms": vm_rms, "von_mises_3sigma": 3 * vm_rms,
              "desplazamiento@1σ": u_rms, "von_mises@1σ": vm_rms, "desplazamiento@3σ": 3 * u_rms, "von_mises@3σ": 3 * vm_rms,
              "u": U[:, :, 0] / max(np.abs(U[:, :, 0]).max(), 1e-30) * u_rms.max()}
    fields["u@1σ"] = fields["u"]; fields["u@3σ"] = 3 * fields["u"]
    if yield_ > 0:
        fields["seguridad@3σ"] = np.clip(yield_ / np.maximum(3 * vm_rms, 1e-9), 0, 50)
    fields["von_mises"] = 3 * vm_rms; fields["desplazamiento"] = 3 * u_rms
    _write(args, m, fields)
    # response PSD of the largest-displacement node, for the chart
    n0 = int(np.argmax(u_rms))
    un = np.einsum("cm,fm->fc", U[n0], H)
    resp = (np.abs(un) ** 2).sum(1) * Sg
    keep = np.linspace(0, len(f) - 1, min(len(f), 400)).astype(int)
    info = m.info()
    info.update({"solver": f"Superposición modal (ARPACK), {len(wn)} modos, combinación cuadrática completa, ζ = {zeta:g}",
                 "total_ms": (time.time() - t0) * 1000, "modes_used": len(wn), "highest_mode_hz": float(wn[-1] / 2 / np.pi)})
    # participation of each mode in the direction (fraction of the mass)
    total = float(r @ (M @ r))
    eff = [(float(Gm[i] / G) ** 2) / total for i in range(len(wn))]
    warn = []
    if sum(eff) < 0.8:
        warn.append(f"Los modos incluidos reúnen el {100 * sum(eff):.0f} % de la masa en esa dirección: sube el número de modos para pasar del 80–90 %")
    out = {
        "grms": _grms(tab), "rms_displacement_mm": float(u_rms.max()), "rms_von_mises_mpa": float(vm_rms.max()),
        "von_mises_3sigma_mpa": float(3 * vm_rms.max()), "safety_factor_3sigma": float(yield_ / (3 * vm_rms.max())) if yield_ > 0 else None,
        "direction": d.tolist(), "input_psd": tab.tolist(),
        "response_psd": [{"f": float(f[i]), "input": float(Sg[i]), "response_mm2_hz": float(resp[i])} for i in keep],
        "modes": [{"mode": i + 1, "frequency_hz": float(wn[i] / 2 / np.pi), "eff_mass": eff[i]} for i in range(len(wn))],
        "cases": [{"name": "1σ", "max_displacement_mm": float(u_rms.max()), "max_von_mises_mpa": float(vm_rms.max())},
                  {"name": "3σ", "max_displacement_mm": float(3 * u_rms.max()), "max_von_mises_mpa": float(3 * vm_rms.max()),
                   "safety_factor": float(yield_ / (3 * vm_rms.max())) if yield_ > 0 else None}],
        "warnings": warn, "solver_card": info,
    }
    return out


# ---------------------------------------------------------------- linear buckling

def buckling(args):
    """Load factors at which the loaded part buckles (linear, Euler type): K φ = −λ K_g(σ₀) φ, with σ₀ the stresses of
    the first load case. λ × the applied loads is the critical load; below 1 it buckles before reaching them."""
    t0 = time.time()
    m, lam, mu, K, rho = _structural(args)
    case, act = _case_conditions(args)
    sup = [c for c in act if c["kind"] in ("fijo", "rodillo")]
    loads = [c for c in act if c["kind"] in ("fuerza", "presion", "gravedad")]
    if not sup or not loads:
        raise ValueError("El pandeo necesita apoyos y las cargas que lo provocan")
    D = _support_dofs(m, sup)
    free = np.setdiff1d(np.arange(m.basis.N), D)
    f = _load_vector(m, loads, rho)
    Kf = K[free][:, free].tocsr()
    solve, free_mem, solver_name = _factor(Kf)
    try:
        u0 = np.zeros(m.basis.N)
        u0[free] = solve(f[free])
        with span("scikit-fem", "tensiones de referencia y rigidez geométrica"):
            sig = linear_stress(lam, mu)(sym_grad(m.basis.interpolate(u0)))
            if m.scale is not None:
                sig = sig * m.scale[None, None, :, None]

            @BilinearForm
            def kg(u, v, w):
                return np.einsum("kl...,mk...,ml...->...", w["s"], v.grad, u.grad)

            Kg = asm(kg, m.basis, s=sig)
        A = (-Kg[free][:, free]).tocsr()
        nm = int(args.get("modes", 4))
        op = spla.LinearOperator(Kf.shape, matvec=solve, dtype=float)
        with span("SciPy ARPACK", f"{nm} modos de pandeo"):
            mu_, vecs = spla.eigsh(A, k=min(nm + 2, Kf.shape[0] - 2), M=Kf, Minv=op, which="LA", tol=1e-8)
    finally:
        free_mem()
    order = np.argsort(-mu_)
    pos = [i for i in order if mu_[i] > 0][:nm]
    if not pos:
        raise ValueError("Con estas cargas no hay pandeo (la pieza está a tracción): invierte la carga o revisa el caso")
    fields, modes = {}, []
    applied = float(np.linalg.norm([f[i].sum() for i in m.basis.split_indices()]))
    for k, i in enumerate(pos):
        lf = 1.0 / mu_[i]
        full = np.zeros(m.basis.N); full[free] = vecs[:, i]
        U = _vertex_vectors(m.basis, full)
        U = U / max(np.abs(U).max(), 1e-30)
        name = f"Modo {k + 1}"
        fields[f"u@{name}"] = U
        fields[f"forma@{name}"] = np.linalg.norm(U, axis=1)
        modes.append({"mode": k + 1, "load_factor": float(lf), "critical_load_n": float(lf * applied), "name": name})
    fields["u"] = fields["u@Modo 1"]; fields["forma"] = fields["forma@Modo 1"]
    st, _, _ = stress_fields(m.basis, u0, lam, mu, m.scale)
    fields["von_mises_referencia"] = st["vm"]
    _write(args, m, fields)
    info = m.info()
    info.update({"solver": f"Autovalores generalizados (ARPACK) con {solver_name}", "total_ms": (time.time() - t0) * 1000})
    return {"modes": modes, "applied_force_n": applied, "reference_max_von_mises_mpa": float(st["vm"].max()),
            "cases": [{"name": md["name"], "load_factor": md["load_factor"], "critical_load_n": md["critical_load_n"]} for md in modes],
            "solver_card": info}


# ---------------------------------------------------------------- heat

def _scalar_basis(m):
    elem = ElementTetP2() if m.kind == "brep" else ElementHex1()
    return Basis(m.mesh, elem, intorder=2), elem


def _thermal_system(m, sb, elem, args, conds):
    """Conduction matrix K, capacity C, convection H, load f and Dirichlet data for the heat conditions."""
    k = float(args["k"])
    with span("scikit-fem", "conducción"):
        @BilinearForm
        def cond(u, v, w):
            return k * dot(grad(u), grad(v))
        K = asm(cond, sb)

        @BilinearForm
        def cap(u, v, w):
            return u * v
        C = asm(cap, sb) * float(args.get("rho_cp", 0.0))
    H = sp.csr_matrix(K.shape)
    f = np.zeros(sb.N)
    fixed, fixed_val, groups = [], [], []
    vol = float(Functional(lambda w: 1.0 + 0 * w.x[0]).assemble(sb))
    for c in conds:
        kind = c["kind"]
        if kind == "calor_volumen":
            q = float(c["value"]) / vol

            @LinearForm
            def src(v, w, q=q):
                return q * v
            f += asm(src, sb)
            continue
        if kind not in ("temperatura", "flujo", "conveccion"):
            continue
        fac = m.facets(c)
        fb = FacetBasis(m.mesh, elem, facets=fac)
        if kind == "temperatura":
            dofs = sb.get_dofs(facets=fac).all()
            fixed.append(dofs); fixed_val.append(np.full(len(dofs), float(c["value"])))
            groups.append((c["name"], dofs))
        elif kind == "flujo":
            area = float(Functional(lambda w: 1.0 + 0 * w.x[0]).assemble(fb))
            q = float(c["value"]) / area

            @LinearForm
            def flux(v, w, q=q):
                return q * v
            f += asm(flux, fb)
        else:
            h = float(c["value"]) * 1e-6               # W/m²K → W/mm²K
            tinf = float(c.get("value2", 20.0))

            @BilinearForm
            def conv(u, v, w, h=h):
                return h * u * v

            @LinearForm
            def conv_f(v, w, h=h, tinf=tinf):
                return h * tinf * v
            H = H + asm(conv, fb)
            f += asm(conv_f, fb)
    if fixed:
        D = np.concatenate(fixed); Dv = np.concatenate(fixed_val)
        D, idx = np.unique(D, return_index=True); Dv = Dv[idx]
    else:
        D, Dv = np.array([], dtype=np.int64), np.array([])
    return K, C, H.tocsr(), f, D, Dv, groups


def _heat_flux_nodes(m, sb, T, k):
    corners = m.mesh.elem.refdom.p
    cb = Basis(m.mesh, sb.elem, quadrature=(corners, np.ones(corners.shape[1])))
    g = cb.interpolate(T).grad  # (3, nel, nc)
    q = k * np.sqrt((g ** 2).sum(0))[:, :, None]
    return _corner_average(m, q)[:, 0]


def _nodal(sb, T):
    return T[sb.nodal_dofs[0]] if sb.nodal_dofs.ndim > 1 else T[sb.nodal_dofs]


def _steady_T(m, sb, elem, args, conds):
    K, C, H, f, D, Dv, groups = _thermal_system(m, sb, elem, args, conds)
    A = (K + H).tocsr()
    if len(D) == 0 and H.nnz == 0:
        raise ValueError("Falta una temperatura fija o una convección: sin ellas la temperatura no está definida")
    T = np.zeros(sb.N)
    T[D] = Dv
    free = np.setdiff1d(np.arange(sb.N), D)
    rhs = f[free] - A[free][:, D] @ Dv
    solve, free_mem, name = _factor(A[free][:, free].tocsr())
    try:
        T[free] = solve(rhs)
    finally:
        free_mem()
    R = A @ T - f
    # heat each fixed-temperature condition puts in (negative: takes out)
    heat_in = {nm: float(R[np.unique(d)].sum()) for nm, d in groups}
    return T, A, f, D, heat_in, name


def thermal(args):
    """Heat conduction, steady or transient (backward Euler): fixed temperatures, heat flow into faces, convection,
    heat generated in the volume. Gives temperatures, heat flux and, transient, how they evolve."""
    t0 = time.time()
    m = Model(args["mesh"], 1.0, None)
    sb, elem = _scalar_basis(m)
    case, act = _case_conditions(args)
    k = float(args["k"])
    fields, cases = {}, []
    if not args.get("transient"):
        T, A, f, D, heat_in, name = _steady_T(m, sb, elem, args, act)
        Tn = _nodal(sb, T)
        fields["temperatura"] = Tn
        fields["flujo_calor"] = _heat_flux_nodes(m, sb, T, k) * 1e6  # W/m²
        cases.append({"name": "Estacionario", "max_temperature_c": float(Tn.max()), "min_temperature_c": float(Tn.min())})
        _write(args, m, fields)
        info = m.info(); info.update({"solver": name + ", elementos escalares", "dofs": int(sb.N), "total_ms": (time.time() - t0) * 1000})
        return {"cases": cases, "max_temperature_c": float(Tn.max()), "min_temperature_c": float(Tn.min()),
                "heat_in_w": heat_in, "solver_card": info}
    # transient
    if float(args.get("rho_cp", 0)) <= 0:
        raise ValueError("La térmica transitoria necesita densidad y calor específico")
    K, C, H, f, D, Dv, _ = _thermal_system(m, sb, elem, args, act)
    t_end, steps = float(args["t_end"]), int(args.get("steps", 50))
    dt = t_end / steps
    A = (C / dt + K + H).tocsr()
    T = np.full(sb.N, float(args.get("t0", 20.0)))
    T[D] = Dv
    free = np.setdiff1d(np.arange(sb.N), D)
    solve, free_mem, name = _factor(A[free][:, free].tocsr())
    snaps = sorted(set(int(round(x)) for x in np.linspace(0, steps, 6)[1:]))
    curve = [{"t": 0.0, "max": float(T.max()), "min": float(T.min()), "mean": float(T.mean())}]
    try:
        for n in range(1, steps + 1):
            rhs = (C / dt) @ T + f
            Tn_ = T.copy()
            Tn_[free] = solve(rhs[free] - A[free][:, D] @ Dv)
            T = Tn_
            Tv = _nodal(sb, T)
            curve.append({"t": n * dt, "max": float(Tv.max()), "min": float(Tv.min()), "mean": float(Tv.mean())})
            if n in snaps:
                nm = f"t = {n * dt:g} s"
                fields[f"temperatura@{nm}"] = Tv
                cases.append({"name": nm, "time_s": n * dt, "max_temperature_c": float(Tv.max()), "min_temperature_c": float(Tv.min())})
            from . import progress
            progress.report(f"Paso {n}/{steps} · t = {n * dt:g} s", n / steps)
    finally:
        free_mem()
    Tv = _nodal(sb, T)
    fields["temperatura"] = Tv
    fields["flujo_calor"] = _heat_flux_nodes(m, sb, T, k) * 1e6
    _write(args, m, fields)
    info = m.info(); info.update({"solver": name + f", Euler implícito, {steps} pasos de {dt:g} s", "dofs": int(sb.N), "total_ms": (time.time() - t0) * 1000})
    return {"cases": cases, "curve": curve, "max_temperature_c": float(Tv.max()), "min_temperature_c": float(Tv.min()), "solver_card": info}


def thermomechanical(args):
    """Steady temperatures from the heat conditions, then the stresses they cause (thermal strain α·(T − T_ref)) together
    with any mechanical load. Supports as in a static study."""
    t0 = time.time()
    if args.get("material_field"):
        raise ValueError("La termomecánica con material equivalente de lattice no está disponible")
    m, lam, mu, K, rho = _structural(args)
    sb, elem = _scalar_basis(m)
    case, act = _case_conditions(args)
    T, *_ = _steady_T(m, sb, elem, args, act)
    alpha, tref = float(args["alpha"]), float(args.get("t_ref", 20.0))
    sup = [c for c in act if c["kind"] in ("fijo", "rodillo")]
    if not sup:
        raise ValueError("La termomecánica necesita apoyos (aunque sean deslizantes) para que la pieza no se desplace libre")
    loads = [c for c in act if c["kind"] in ("fuerza", "presion", "gravedad")]
    f = _load_vector(m, loads, rho) if loads else np.zeros(m.basis.N)
    dTq = sb.interpolate(T - tref)
    c3 = (3 * lam + 2 * mu) * alpha
    with span("scikit-fem", "carga térmica"):
        @LinearForm
        def th(v, w):
            s = c3 * w["dT"]
            return s * (v.grad[0, 0] + v.grad[1, 1] + v.grad[2, 2])
        fth = asm(th, m.basis, dT=dTq)
    D = _support_dofs(m, sup)
    free = np.setdiff1d(np.arange(m.basis.N), D)
    solve, free_mem, name = _factor(K[free][:, free].tocsr())
    try:
        u = np.zeros(m.basis.N)
        u[free] = solve((f + fth)[free])
    finally:
        free_mem()
    corners = m.mesh.elem.refdom.p
    cb = Basis(m.mesh, sb.elem, quadrature=(corners, np.ones(corners.shape[1])))
    dTc = cb.interpolate(T - tref).value  # (nel, nc)
    S = stress_components(m, u, lam, mu, dT=dTc, alpha=alpha)
    vm = vm_of(S)
    U = _vertex_vectors(m.basis, u)
    umag = np.linalg.norm(U, axis=1)
    yield_ = float(args.get("yield", 0) or 0)
    Tn = _nodal(sb, T)
    fields = {"temperatura": Tn, "von_mises": vm, "desplazamiento": umag, "u": U,
              "s_xx": S[:, 0], "s_yy": S[:, 1], "s_zz": S[:, 2]}
    if yield_ > 0:
        fields["seguridad"] = np.clip(yield_ / np.maximum(vm, 1e-9), 0, 50)
    _write(args, m, fields)
    info = m.info(); info.update({"solver": name + " (térmica y luego mecánica)", "total_ms": (time.time() - t0) * 1000})
    return {"cases": [{"name": case["name"], "max_von_mises_mpa": float(vm.max()), "max_displacement_mm": float(umag.max()),
                       "max_temperature_c": float(Tn.max()), "min_temperature_c": float(Tn.min()),
                       "safety_factor": float(yield_ / vm.max()) if yield_ > 0 and vm.max() > 0 else None}],
            "max_temperature_c": float(Tn.max()), "min_temperature_c": float(Tn.min()), "solver_card": info}
