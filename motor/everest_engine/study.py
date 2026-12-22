"""Simulation studies (the "Estudio" node): one model, several load cases, and a record of how it was solved.

Static: supports (fixed, or sliding on a face whose normal follows an axis), loads (total force on faces, pressure,
gravity or acceleration), grouped in load cases with a weight each. Cases with the same supports share one
factorisation. Every case gets its own fields (von Mises, principal stresses, displacement, safety factor, strain
energy), and the envelope over all cases is written too.

Modal: frequencies, mode shapes and, when the part is held, the effective mass of each mode per direction.

Every answer carries the solver sheet: solver and versions, element type, mesh size and quality, residual, balance of
loads and reactions, times; optionally a convergence check against a finer mesh.
"""
import json
import os
import time

import numpy as np
import scipy.sparse as sp
import scipy.sparse.linalg as spla
import meshio
from skfem import (MeshTet, ElementTetP2, ElementHex1, ElementVector, Basis, FacetBasis, Functional, LinearForm, asm)
from skfem.models.elasticity import lame_parameters, linear_stress, sym_grad

from . import fastasm, solvers
from .fea import mesh_brep, mesh_voxels, facets_on, _surface, _cells, _vm, _rigid_modes
from .io import write_field
from .trace import span, traced

G = 9806.65  # mm/s² per g

ELEMENT_NAMES = {"brep": "Tetraedro cuadrático de 10 nodos (gmsh)", "voxel": "Hexaedro lineal de 8 nodos (rejilla de vóxeles)"}


# ---------------------------------------------------------------- model

class Model:
    def __init__(self, spec, hmul=1.0, material_field=None):
        t = time.time()
        self.kind = spec["kind"]
        if self.kind == "brep":
            self.h = spec["h"] * hmul
            self.mesh = mesh_brep(spec["brep"], self.h, spec.get("round_by", 12), spec["h_min"] * hmul if spec.get("h_min") else None, spec.get("algorithm", 1))
            self.elem = ElementVector(ElementTetP2())
            self.tol = max(0.02, 0.05 * self.h)
        else:
            self.h = spec["h"] * hmul
            occ = np.load(spec["occupancy"])
            if hmul != 1.0:
                occ = _refine_occupancy(occ, hmul)
            # cells joined to the rest only by an edge or a corner, and loose islands, make the matrix singular:
            # the calculation keeps the largest face-connected piece and says how much it left out
            from scipy import ndimage
            lab, nlab = ndimage.label(occ)
            self.islands_removed_pct = 0.0
            if nlab > 1:
                sizes = np.bincount(lab.ravel())[1:]
                main = int(np.argmax(sizes)) + 1
                self.islands_removed_pct = float(100 * (sizes.sum() - sizes[main - 1]) / sizes.sum())
                occ = lab == main
            self.mesh = mesh_voxels(occ, spec["origin"], self.h if hmul == 1.0 else spec["h"] * hmul)
            self.elem = ElementVector(ElementHex1())
            self.tol = 0.75 * self.h
        self.basis = Basis(self.mesh, self.elem, intorder=2)
        self.scale = _material_scale(self.mesh, material_field) if material_field else None
        self.mesh_ms = (time.time() - t) * 1000
        self._facets = {}

    def facets(self, cond):
        key = cond["tris"]
        if key not in self._facets:
            self._facets[key] = facets_on(self.mesh, key, self.tol)
        f = self._facets[key]
        if len(f) == 0:
            raise ValueError(f"«{cond['name']}» no toca ninguna cara de la malla de cálculo: revisa las caras elegidas")
        return f

    def info(self):
        q = quality(self.mesh)
        return {
            "element": ELEMENT_NAMES[self.kind], "elements": int(self.mesh.t.shape[1]), "nodes": int(self.mesh.p.shape[1]),
            "dofs": int(self.basis.N), "h_mm": float(self.h), "quality_min": float(q.min()), "quality_mean": float(q.mean()),
            "quality_bad_pct": float((q < 0.2).mean() * 100), "mesh_ms": self.mesh_ms,
            "islands_removed_pct": float(getattr(self, "islands_removed_pct", 0.0)),
        }


def _refine_occupancy(occ, hmul):
    """Occupancy for a finer voxel mesh (convergence check): each cell split by nearest sampling."""
    f = 1.0 / hmul
    nz, ny, nx = occ.shape
    iz = np.minimum((np.arange(int(round(nz * f))) / f).astype(int), nz - 1)
    iy = np.minimum((np.arange(int(round(ny * f))) / f).astype(int), ny - 1)
    ix = np.minimum((np.arange(int(round(nx * f))) / f).astype(int), nx - 1)
    return occ[np.ix_(iz, iy, ix)]


def _material_scale(mesh, mf):
    """Stiffness factor per element from a grid (a lattice as its equivalent material: E*/E of its local density)."""
    g = np.load(mf["npy"]).astype(float)
    o = np.asarray(mf["origin"], dtype=float); h = float(mf["h"])
    c = mesh.p[:, mesh.t].mean(axis=1)
    nz, ny, nx = g.shape
    ix = np.clip(((c[0] - o[0]) / h).astype(int), 0, nx - 1)
    iy = np.clip(((c[1] - o[1]) / h).astype(int), 0, ny - 1)
    iz = np.clip(((c[2] - o[2]) / h).astype(int), 0, nz - 1)
    return np.maximum(g[iz, iy, ix], 1e-6)


@traced("NumPy (código EVEREST en Python)", "calidad de malla")
def quality(mesh):
    """Per element, 1 = ideal. Tetrahedra: mean ratio 12·(3V)^(2/3)/Σl² on the corners. Voxel hexahedra are cubes: 1."""
    if not isinstance(mesh, MeshTet):
        return np.ones(mesh.t.shape[1])
    p = mesh.p[:, mesh.t[:4]]  # (3, 4, nel)
    a, b, c, d = p[:, 0], p[:, 1], p[:, 2], p[:, 3]
    V = np.abs(np.einsum("ie,ie->e", b - a, np.cross(c - a, d - a, axis=0))) / 6
    l2 = sum(((x - y) ** 2).sum(0) for x, y in [(a, b), (a, c), (a, d), (b, c), (b, d), (c, d)])
    return np.clip(12 * (3 * V) ** (2 / 3) / np.maximum(l2, 1e-30), 0, 1)


# ---------------------------------------------------------------- conditions

def _support_dofs(m, conds):
    """Dofs held by the supports: fixed faces hold all three, sliding faces the one along their normal axis."""
    D = []
    for c in conds:
        f = m.facets(c)
        if c["kind"] == "fijo":
            D.append(m.basis.get_dofs(facets=f).all())
        elif c["kind"] == "rodillo":
            n = _mean_normal(m.mesh, f)
            k = int(np.argmax(np.abs(n)))
            if abs(n[k]) < 0.985:
                raise ValueError(f"«{c['name']}»: un apoyo deslizante necesita una cara plana perpendicular a X, Y o Z "
                                 f"(su normal es {n[0]:.2f}, {n[1]:.2f}, {n[2]:.2f})")
            D.append(m.basis.get_dofs(facets=f).all([f"u^{k + 1}"]))
    return np.unique(np.concatenate(D)) if D else np.array([], dtype=np.int64)


def _mean_normal(mesh, facets):
    fv = mesh.p[:, mesh.facets[:, facets]]
    n = np.cross(fv[:, 1].T - fv[:, 0].T, fv[:, 2].T - fv[:, 0].T)
    n = (n / np.maximum(np.linalg.norm(n, axis=1), 1e-30)[:, None])
    # facets of one face may be wound either way: align them to the first before averaging
    n *= np.sign(n @ n[0])[:, None]
    s = n.sum(0)
    return s / max(np.linalg.norm(s), 1e-30)


def _load_vector(m, conds, rho):
    """Right-hand side of one case: forces (total over the faces), pressures and accelerations."""
    f = np.zeros(m.basis.N)
    for c in conds:
        kind = c["kind"]
        if kind in ("fuerza", "presion"):
            fac = m.facets(c)
            fb = FacetBasis(m.mesh, m.elem, facets=fac)
            area = Functional(lambda w: 1.0 + 0 * w.x[0]).assemble(fb)
            tr = np.asarray(c.get("vector", [0, 0, 0]), dtype=float) / area if kind == "fuerza" else np.zeros(3)
            p = float(c.get("value", 0.0)) if kind == "presion" else 0.0

            @LinearForm
            def traction(v, w, tr=tr, p=p):
                n = w.n
                return (tr[0] - p * n[0]) * v[0] + (tr[1] - p * n[1]) * v[1] + (tr[2] - p * n[2]) * v[2]

            with span("scikit-fem", "cargas en caras"):
                f += asm(traction, fb)
        elif kind == "gravedad":
            if rho <= 0:
                raise ValueError(f"«{c['name']}»: la gravedad necesita la densidad del material")
            g = np.asarray(c.get("vector", [0, 0, -1]), dtype=float) * G * rho  # N/mm³

            @LinearForm
            def body(v, w, g=g):
                return g[0] * v[0] + g[1] * v[1] + g[2] * v[2]

            with span("scikit-fem", "peso propio / aceleración"):
                f += asm(body, Basis(m.mesh, m.elem, intorder=2))
    return f


# ---------------------------------------------------------------- results

@traced("NumPy (código EVEREST en Python)", "tensiones, principales y energía")
def stress_fields(basis, u, lam, mu, scale=None):
    """Nodal von Mises, principal stresses s1 ≥ s2 ≥ s3, strain energy density; and the peak at the integration points."""
    m = basis.mesh
    corners = m.elem.refdom.p
    cb = Basis(m, basis.elem, quadrature=(corners, np.ones(corners.shape[1])))
    sc = linear_stress(lam, mu)(sym_grad(cb.interpolate(u)))  # (3,3,nel,nv)
    if scale is not None:
        sc = sc * scale[None, None, :, None]
    ui = basis.interpolate(u)
    eps = sym_grad(ui)
    sg = linear_stress(lam, mu)(eps)
    if scale is not None:
        sg = sg * scale[None, None, :, None]
    gauss = float(_vm(sg).max())
    energy_e = 0.5 * np.einsum("ijeq,ijeq->eq", sg, eps).mean(axis=1)
    vm_c = _vm(sc)
    S = np.moveaxis(sc, (0, 1), (-2, -1))  # (nel, nv, 3, 3)
    ev = np.linalg.eigvalsh(S)              # ascending
    s1_c, s3_c = ev[..., 2], ev[..., 0]
    nn = m.p.shape[1]
    acc = {k: np.zeros(nn) for k in ("vm", "s1", "s3", "en")}
    cnt = np.zeros(nn)
    for k in range(m.t.shape[0]):
        np.add.at(acc["vm"], m.t[k], vm_c[:, k]); np.add.at(acc["s1"], m.t[k], s1_c[:, k])
        np.add.at(acc["s3"], m.t[k], s3_c[:, k]); np.add.at(acc["en"], m.t[k], energy_e)
        np.add.at(cnt, m.t[k], 1)
    n = np.maximum(cnt, 1)
    return {k: v / n for k, v in acc.items()}, gauss, energy_e


def _vertex_vectors(basis, u):
    return u[basis.nodal_dofs].T


# ---------------------------------------------------------------- static

def _factor(Kf):
    """A solver for many right-hand sides with one matrix."""
    n = Kf.shape[0]
    if solvers.use_pardiso(n):
        fac = solvers.SpdFactor(Kf)
        return fac.solve, fac.free, solvers.LIB + f" (directo, {solvers.threads()} hilos)"
    if n < 150_000:
        with span("SciPy · SuperLU", "factorizar"):
            lu = spla.splu(Kf.tocsc(), permc_spec="MMD_AT_PLUS_A", diag_pivot_thresh=0.0, options={"SymmetricMode": True})
        return lu.solve, (lambda: None), "SciPy SuperLU (directo, 1 hilo)"
    import pyamg
    with span("PyAMG", "preparar multimalla"):
        ml = pyamg.smoothed_aggregation_solver(Kf, max_coarse=500)

    def solve(b):
        with span("PyAMG", "resolver (gradiente conjugado)"):
            return ml.solve(b, tol=1e-9, accel="cg", maxiter=600)
    return solve, (lambda: None), "PyAMG (multimalla + gradiente conjugado)"


def _solve_static(args, hmul=1.0):
    t0 = time.time()
    m = Model(args["mesh"], hmul, args.get("material_field"))
    E, nu, rho = args["E"], args["nu"], args.get("rho", 0.0)
    lam, mu = lame_parameters(E, nu)
    K = fastasm.stiffness(m.basis, lam, mu, m.scale)
    t_asm = time.time()
    conds = {c["id"]: c for c in args["conditions"]}
    cases = args["cases"]
    yield_ = float(args.get("yield", 0) or 0)
    out_cases, fields, groups = [], {}, {}
    for case in cases:
        active = [conds[i] for i in case["conditions"] if i in conds]
        sup = [c for c in active if c["kind"] in ("fijo", "rodillo")]
        loads = [c for c in active if c["kind"] in ("fuerza", "presion", "gravedad")]
        if not sup:
            raise ValueError(f"El caso «{case['name']}» no tiene apoyos: la pieza se movería libremente")
        if not loads:
            raise ValueError(f"El caso «{case['name']}» no tiene cargas")
        D = _support_dofs(m, sup)
        f = _load_vector(m, loads, rho)
        groups.setdefault(tuple(sorted(c["id"] for c in sup)), (D, []))[1].append((case, f))
    solver_name = ""
    worst = (-1.0, None)
    t_solve = 0.0
    for key, (D, items) in groups.items():
        free = np.setdiff1d(np.arange(m.basis.N), D)
        Kf = K[free][:, free].tocsr()
        ts = time.time()
        solve, free_mem, solver_name = _factor(Kf)
        try:
            for case, f in items:
                u = np.zeros(m.basis.N)
                u[free] = solve(f[free])
                res = float(np.linalg.norm(Kf @ u[free] - f[free]) / max(np.linalg.norm(f[free]), 1e-30))
                if not np.isfinite(res) or res > 1e-5:
                    raise ValueError(f"El caso «{case['name']}» no se pudo resolver (residuo {res:.1e}): la pieza no está bien "
                                     "sujeta y puede moverse como sólido rígido. Añade o revisa los apoyos")
                react = K @ u - f
                applied = np.array([f[i].sum() for i in m.basis.split_indices()])
                reacted = np.array([react[np.intersect1d(i, D)].sum() for i in m.basis.split_indices()])
                balance = float(np.linalg.norm(applied + reacted) / max(np.linalg.norm(applied), 1e-12) * 100)
                st, gauss, energy_e = stress_fields(m.basis, u, lam, mu, m.scale)
                U = _vertex_vectors(m.basis, u)
                umag = np.linalg.norm(U, axis=1)
                name = case["name"]
                fields[f"von_mises@{name}"] = st["vm"]
                fields[f"s1@{name}"] = st["s1"]
                fields[f"s3@{name}"] = st["s3"]
                fields[f"desplazamiento@{name}"] = umag
                fields[f"u@{name}"] = U
                fields[f"energia@{name}"] = st["en"]
                if yield_ > 0:
                    fields[f"seguridad@{name}"] = np.clip(yield_ / np.maximum(st["vm"], 1e-9), 0, 50)
                compliance = float(f @ u)
                out_cases.append({
                    "name": name, "weight": float(case.get("weight", 1.0)),
                    "max_von_mises_mpa": float(st["vm"].max()), "max_von_mises_gauss_mpa": gauss,
                    "max_s1_mpa": float(st["s1"].max()), "min_s3_mpa": float(st["s3"].min()),
                    "max_displacement_mm": float(umag.max()), "applied_force_n": float(np.linalg.norm(applied)),
                    "reaction_error_pct": balance, "residual": res, "compliance_nmm": compliance,
                    "safety_factor": float(yield_ / st["vm"].max()) if yield_ > 0 and st["vm"].max() > 1e-6 * yield_ else None,
                })
                if umag.max() > worst[0]:
                    worst = (float(umag.max()), U)
        finally:
            free_mem()
        t_solve += time.time() - ts
    # envelope over the cases, and the weighted strain energy (what drives graded lattices and the optimiser)
    names = [c["name"] for c in out_cases]
    fields["von_mises"] = np.max([fields[f"von_mises@{n}"] for n in names], axis=0)
    fields["s1"] = np.max([fields[f"s1@{n}"] for n in names], axis=0)
    fields["s3"] = np.min([fields[f"s3@{n}"] for n in names], axis=0)
    fields["desplazamiento"] = np.max([fields[f"desplazamiento@{n}"] for n in names], axis=0)
    fields["u"] = worst[1]
    wsum = sum(c["weight"] for c in out_cases) or 1.0
    fields["energia_deformacion"] = sum(c["weight"] * fields[f"energia@{c['name']}"] for c in out_cases) / wsum
    if yield_ > 0:
        fields["seguridad"] = np.min([fields[f"seguridad@{n}"] for n in names], axis=0)
    info = m.info()
    info.update({"solver": solver_name, "assembly": f"EVEREST ensamblado rápido ({fastasm.threads()} hilos)",
                 "assembly_ms": (t_asm - t0) * 1000 - m.mesh_ms, "solve_ms": t_solve * 1000, "load_cases": len(out_cases),
                 "factorizations": len(groups)})
    return m, fields, out_cases, info


def static(args):
    t = time.time()
    if os.environ.get("EVEREST_STUDY_DUMP"):
        json.dump(args, open(os.environ["EVEREST_STUDY_DUMP"], "w"))
    m, fields, cases, info = _solve_static(args)
    with span("meshio", "escribir resultados"):
        meshio.write(args["vtu"], meshio.Mesh(m.mesh.p.T, _cells(m.mesh), point_data={k: np.asarray(v) for k, v in fields.items()}))
    write_field(args["field"], m.mesh.p.T, _surface(m.mesh), fields)
    out = {"cases": cases, "solver_card": info}
    if args.get("convergence"):
        _, _, fine, finfo = _solve_static(args, hmul=1 / 1.5)
        conv = []
        for a, b in zip(cases, fine):
            du = abs(b["max_displacement_mm"] - a["max_displacement_mm"]) / max(b["max_displacement_mm"], 1e-30) * 100
            ds = abs(b["max_von_mises_mpa"] - a["max_von_mises_mpa"]) / max(b["max_von_mises_mpa"], 1e-30) * 100
            conv.append({"case": a["name"], "displacement_change_pct": du, "stress_change_pct": ds,
                         "fine_max_displacement_mm": b["max_displacement_mm"], "fine_max_von_mises_mpa": b["max_von_mises_mpa"],
                         "converged": bool(du < 2 and ds < 10)})
        out["convergence"] = {"fine_h_mm": finfo["h_mm"], "fine_elements": finfo["elements"], "cases": conv}
    out["solver_card"]["total_ms"] = (time.time() - t) * 1000
    return out


# ---------------------------------------------------------------- modal

def modal(args):
    t = time.time()
    m = Model(args["mesh"], 1.0, args.get("material_field"))
    E, nu, rho = args["E"], args["nu"], args["rho"]
    lam, mu = lame_parameters(E, nu)
    K = fastasm.stiffness(m.basis, lam, mu, m.scale)
    M = fastasm.mass(m.basis, rho, m.scale)
    sup = [c for c in args["conditions"] if c["kind"] in ("fijo", "rodillo")]
    D = _support_dofs(m, sup) if sup else np.array([], dtype=np.int64)
    free = np.setdiff1d(np.arange(m.basis.N), D)
    if len(free) > 400_000:
        raise ValueError(f"Malla demasiado fina para el modal ({len(free):,} grados de libertad, máximo 400 000): aumenta el tamaño de elemento")
    Kc, Mc = K[free][:, free].tocsr(), M[free][:, free].tocsr()
    n = int(args.get("modes", 6))
    rigid = 0 if sup else 6
    ts = time.time()
    from .fea import _shift_invert
    vals, vecs = _shift_invert(Kc, Mc, n + rigid)
    order = np.argsort(vals)
    vals, vecs = vals[order], vecs[:, order]
    if rigid:
        flex = vals > 1e-6 * vals.max()
        vals, vecs = vals[flex][:n], vecs[:, flex][:, :n]
    freqs = np.sqrt(np.maximum(vals, 0)) / (2 * np.pi)
    fields, modes = {}, []
    # effective mass per direction: (φᵀ M r)² / (φᵀ M φ), r = unit rigid translation; only meaningful when held
    total = []
    rs = []
    for k in range(3):
        r = np.zeros(m.basis.N)
        r[m.basis.split_indices()[k]] = 1
        rs.append(r)
        total.append(float(r @ (M @ r)))
    cum = np.zeros(3)
    for i in range(len(freqs)):
        full = np.zeros(m.basis.N)
        full[free] = vecs[:, i]
        mm = float(full @ (M @ full))
        eff = [float((full @ (M @ rs[k])) ** 2 / mm / total[k]) if sup else 0.0 for k in range(3)]
        cum += eff
        U = _vertex_vectors(m.basis, full)
        U = U / max(np.abs(U).max(), 1e-30)
        fields[f"modo_{i + 1}"] = U
        fields[f"modo_{i + 1}_amplitud"] = np.linalg.norm(U, axis=1)
        modes.append({"mode": i + 1, "frequency_hz": float(freqs[i]), "eff_mass_x": eff[0], "eff_mass_y": eff[1], "eff_mass_z": eff[2],
                      "cum_x": float(cum[0]), "cum_y": float(cum[1]), "cum_z": float(cum[2])})
    with span("meshio", "escribir resultados"):
        meshio.write(args["vtu"], meshio.Mesh(m.mesh.p.T, _cells(m.mesh), point_data={k: np.asarray(v) for k, v in fields.items()}))
    write_field(args["field"], m.mesh.p.T, _surface(m.mesh), fields)
    info = m.info()
    info.update({"solver": "SciPy ARPACK (inversión con desplazamiento) + " + (solvers.LIB if solvers.use_pardiso(len(free)) else "SuperLU"),
                 "assembly": f"EVEREST ensamblado rápido ({fastasm.threads()} hilos)", "solve_ms": (time.time() - ts) * 1000,
                 "total_ms": (time.time() - t) * 1000, "mass_kg": total[0] * 1000, "held": bool(sup)})
    return {"modes": modes, "solver_card": info}


# ---------------------------------------------------------------- mesh preview and sections

def mesh_preview(args):
    """The calculation mesh before solving: its surface, with the quality of the worst element at each vertex."""
    m = Model(args["mesh"])
    q = quality(m.mesh)
    worst = np.ones(m.mesh.p.shape[1])
    for k in range(m.mesh.t.shape[0]):
        np.minimum.at(worst, m.mesh.t[k], q)
    tris = _surface(m.mesh)
    write_field(args["field"], m.mesh.p.T, tris, {"calidad": worst})
    return m.info()


def section(args):
    """Cut through the volume by a plane: triangles with the values of a field inside the part (marching tetrahedra on
    the corner nodes; hexahedra are split into six tetrahedra)."""
    with span("meshio", "leer resultados"):
        r = meshio.read(args["vtu"])
    pts = np.asarray(r.points, dtype=float)
    name = args["name"]
    vals = np.asarray(r.point_data[name], dtype=float)
    if vals.ndim > 1:
        vals = np.linalg.norm(vals[:, :3], axis=1)
    tets = []
    for c in r.cells:
        if c.type.startswith("tetra"):
            tets.append(c.data[:, :4])
        elif c.type.startswith("hexahedron"):
            h = c.data[:, :8]
            for a in ([0, 1, 2, 6], [0, 2, 3, 6], [0, 3, 7, 6], [0, 7, 4, 6], [0, 4, 5, 6], [0, 5, 1, 6]):  # around the 0–6 diagonal
                tets.append(h[:, a])
    T = np.concatenate(tets)
    p0 = np.asarray(args["point"], dtype=float)
    nrm = np.asarray(args["normal"], dtype=float)
    nrm /= np.linalg.norm(nrm)
    with span("NumPy (código EVEREST en Python)", "corte por un plano"):
        d = (pts - p0) @ nrm
        dt = d[T]
        cut = (dt.min(1) < 0) & (dt.max(1) > 0)
        T, dt = T[cut], dt[cut]
        out_p, out_v = [], []
        edges = [(0, 1), (0, 2), (0, 3), (1, 2), (1, 3), (2, 3)]
        for k in range(len(T)):
            ip, iv = [], []
            for a, b in edges:
                da, db = dt[k, a], dt[k, b]
                if (da < 0) != (db < 0):
                    t = da / (da - db)
                    ia, ib = T[k, a], T[k, b]
                    ip.append(pts[ia] + t * (pts[ib] - pts[ia]))
                    iv.append(vals[ia] + t * (vals[ib] - vals[ia]))
            if len(ip) == 3:
                out_p += ip; out_v += iv
            elif len(ip) == 4:
                # a quad: order around its centre, two triangles
                P = np.array(ip); c = P.mean(0)
                u = P[0] - c; w = np.cross(nrm, u)
                o = np.argsort(np.arctan2((P - c) @ w, (P - c) @ u))
                for tri in ([o[0], o[1], o[2]], [o[0], o[2], o[3]]):
                    out_p += [ip[j] for j in tri]; out_v += [iv[j] for j in tri]
    P = np.array(out_p) if out_p else np.zeros((0, 3))
    tris = np.arange(len(P)).reshape(-1, 3)
    write_field(args["field"], P, tris, {name: np.array(out_v)})
    return {"triangles": int(len(tris)), "min": float(np.min(out_v)) if out_v else 0.0, "max": float(np.max(out_v)) if out_v else 0.0}
