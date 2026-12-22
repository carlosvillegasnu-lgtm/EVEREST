"""Topology optimisation of fluid channels (tramo 6) on EVEREST's flow solver.

Every cell of the design space has a fluid density ρ (1 fluid, 0 solid); the solid is a porous Brinkman medium,
α(ρ) = α_max·q·(1 − ρ)/(q + ρ), so the same Stokes system describes both (Borrvall & Petersson 2003).
Objectives:
  «perdida»: minimum pressure drop (mean inlet pressure − outlet) at the given inflow, under a fluid-volume limit.
  «termico»: a cold plate — minimum mean temperature of the heated faces, under a pressure-drop limit (and,
             optionally, a fluid-volume limit). Conjugate heat with conductivity and advection interpolated in ρ.
Sensitivities by discrete adjoints (checked against finite differences). Filter, Heaviside projection and the LPBF
overhang filter (applied to the solid, so channel roofs are self-supporting) as in topo.py. MMA optimiser.
"""
import os
import time

import numpy as np
import scipy.sparse as sp

from . import progress, solvers
from .flow import Grid, Faces, _assemble, _unpack, _cells_near, AX
from .topo import MMA, Chain
from .trace import span, traced

LIB = "EVEREST optimización de fluidos (NumPy/SciPy)"


class _Mask:
    def __init__(self, occ):
        self.occ = occ
        self.shape = occ.shape


def _lu(A):
    import pypardiso
    s = pypardiso.PyPardisoSolver(mtype=11)
    A = A.tocsr()
    s.factorize(A)
    return s, A


def _solve(s, A, b):
    """Solve with the factorisation; if pivoting went wrong (a nearly blocked design), fall back to SuperLU."""
    x = np.asarray(s.solve(A, b))
    r = np.linalg.norm(A @ x - b) / max(np.linalg.norm(b), 1e-300)
    if not np.isfinite(r) or r > 1e-6:
        import scipy.sparse.linalg as spla
        x = spla.spsolve(A.tocsc(), b)
    return x


def _faces_of_cells(g, fc):
    """For each unknown face: its two cells' flat indices (−1 if outside the grid or not design)."""
    out = []
    for d in range(3):
        kji = np.nonzero(fc.uid[d] >= 0)
        r = fc.uid[d][kji]
        cells = []
        for sgn in (0, -1):
            c = (kji[0] + sgn * AX[d][0], kji[1] + sgn * AX[d][1], kji[2] + sgn * AX[d][2])
            ok = g.cell(c, g.F)
            flat = np.where(ok, np.ravel_multi_index(tuple(np.clip(c[a], 0, g.shape[a] - 1) for a in range(3)), g.shape), -1)
            cells.append(flat)
        out.append((r, cells[0], cells[1]))
    return out


def _energy_matrix(g, fc, U, kc, rc, heat_rows, heat_w, Q):
    """Energy over the design cells: conduction (arithmetic mean k on faces), upwind advection, inlets at T_in.
    Returns E, rhs and what the adjoint needs (face lists for k and u)."""
    h = g.h
    ids = -np.ones(g.shape, np.int64)
    ids[g.F] = np.arange(g.np)
    rows, cols, vals = [], [], []
    rhs = np.zeros(g.np)
    diag = np.zeros(g.np)
    cond_faces = []  # (a, b) interior faces for the conductivity sensitivity
    adv = []         # (d, kji face coords, a, b) for the velocity sensitivity
    for d in range(3):
        # conduction between neighbouring design cells
        a_ = np.nonzero(g.F)
        b_ = (a_[0] + AX[d][0], a_[1] + AX[d][1], a_[2] + AX[d][2])
        ok = g.cell(b_, g.F)
        ia = ids[a_][ok]; ib = ids[tuple(x[ok] for x in b_)]
        kf = 0.5 * (kc.ravel()[np.ravel_multi_index(tuple(x[ok] for x in a_), g.shape)] + kc.ravel()[np.ravel_multi_index(tuple(x[ok] for x in b_), g.shape)])
        cnd = kf / h ** 2
        np.add.at(diag, ia, cnd); np.add.at(diag, ib, cnd)
        rows += [ia, ib]; cols += [ib, ia]; vals += [-cnd, -cnd]
        cond_faces.append((ia, ib, np.ravel_multi_index(tuple(x[ok] for x in a_), g.shape), np.ravel_multi_index(tuple(x[ok] for x in b_), g.shape)))
        # advection through every face that carries velocity (interior, inlet, outlet)
        kji = np.nonzero((fc.status[d] == 1) | (fc.status[d] == 2) | (fc.status[d] == 4))
        u = U[d][kji]
        cm = (kji[0] - AX[d][0], kji[1] - AX[d][1], kji[2] - AX[d][2])
        cp = kji
        okm, okp = g.cell(cm, g.F), g.cell(cp, g.F)
        im = np.where(okm, ids[tuple(np.clip(cm[a], 0, g.shape[a] - 1) for a in range(3))], -1)
        ip = np.where(okp, ids[tuple(np.clip(cp[a], 0, g.shape[a] - 1) for a in range(3))], -1)
        F = rc * u / h  # from minus to plus
        tin = fc.tin[d][kji]
        st = fc.status[d][kji]
        # u > 0: leaves minus (diag of minus), enters plus carrying T_minus
        pos = F > 0
        m1 = pos & (im >= 0); np.add.at(diag, im[m1], F[m1])
        m2 = pos & (ip >= 0) & (im >= 0); rows.append(ip[m2]); cols.append(im[m2]); vals.append(-F[m2])
        m3 = pos & (ip >= 0) & (im < 0) & (st == 4); np.add.at(rhs, ip[m3], F[m3] * tin[m3])
        neg = ~pos
        n1 = neg & (ip >= 0); np.add.at(diag, ip[n1], -F[n1])
        n2 = neg & (im >= 0) & (ip >= 0); rows.append(im[n2]); cols.append(ip[n2]); vals.append(F[n2])
        n3 = neg & (im >= 0) & (ip < 0) & (st == 4); np.add.at(rhs, im[n3], -F[n3] * tin[n3])
        adv.append((d, kji, im, ip, st))
    np.add.at(rhs, heat_rows, heat_w * Q / h ** 3)
    rows.append(np.arange(g.np)); cols.append(np.arange(g.np)); vals.append(diag)
    E = sp.csr_matrix((np.concatenate(vals), (np.concatenate(rows), np.concatenate(cols))), shape=(g.np, g.np))
    return E, rhs, cond_faces, adv, ids


@traced(LIB, "optimización topológica de fluidos (Brinkman + MMA)")
def optimize(args):
    t0 = time.time()
    if os.environ.get("EVEREST_FLUIDOPT_DUMP"):
        import json
        json.dump(args, open(os.environ["EVEREST_FLUIDOPT_DUMP"], "w"))
    occ = np.load(args["grid"]).astype(np.uint8)     # 0 outside, 1 design
    g = Grid(occ > 0, None, args["origin"], args["h"])
    rho_f, mu = float(args["fluid_rho"]), float(args["fluid_mu"])
    conds = args["conditions"]
    inlets = [c for c in conds if c["kind"] == "entrada"]
    outlets = [c for c in conds if c["kind"] == "salida"]
    if not inlets or not outlets:
        raise ValueError("La optimización de fluidos necesita una entrada y una salida en el espacio de diseño")
    fc = Faces(g, inlets, outlets)
    objective = args.get("objective", "perdida")
    volfrac = float(args.get("volume_fraction", 0.3))
    dp_lim = float(args.get("pressure_limit", 0) or 0)
    iters = int(args.get("iterations", 60))
    live = args.get("live")
    h = g.h
    L = min(np.array(g.shape) * h)
    amax = 2.5e3 * mu / h ** 2
    q = 0.1
    # cells next to inlets and outlets stay fluid
    forced = np.zeros(g.shape, bool)
    for d in range(3):
        kji = np.nonzero((fc.status[d] == 4) | (fc.status[d] == 2))
        for sgn in (0, -1):
            c = (kji[0] + sgn * AX[d][0], kji[1] + sgn * AX[d][1], kji[2] + sgn * AX[d][2])
            ok = g.cell(c, g.F)
            forced[tuple(x[ok] for x in c)] = True
    from scipy import ndimage
    forced = ndimage.binary_dilation(forced, iterations=1) & g.F
    # heat (cold plate)
    heat_rows = np.zeros(0, np.int64); heat_w = np.zeros(0); Qtot = 0.0
    if objective == "termico":
        hs = [c for c in conds if c["kind"] == "flujo"]
        if not hs:
            raise ValueError("La optimización térmica necesita «Calor entrante» en las caras calientes")
        ids = -np.ones(g.shape, np.int64); ids[g.F] = np.arange(g.np)
        rows_, ws_ = [], []
        for c in hs:
            kji, wA = _cells_near(g, c["tris"], g.F, c["name"])
            rows_.append(ids[kji]); ws_.append(float(c["value"]) * wA / wA.sum())
            Qtot += float(c["value"])
        heat_rows = np.concatenate(rows_); heat_w = np.concatenate(ws_) / max(Qtot, 1e-30)
        k_s, k_f = float(args["solid_k"]), float(args["fluid_k"])
        rc = rho_f * float(args["fluid_cp"])
        heated = np.zeros(g.np); np.add.at(heated, heat_rows, heat_w)
        wobj = heated / heated.sum()  # mean temperature of the heated cells (weighted by heat)
    # design variables: fluid density in the free design cells
    free = g.F & ~forced
    dv = free[g.F]
    nvar = int(dv.sum())
    mask = _Mask(np.where(g.F, 1, 0).astype(np.uint8))
    rmin = max(1.5, float(args.get("min_member", 0) or 0) / (2 * h * 1000) + 0.5)
    sym = [{"z": 0, "y": 1, "x": 2}[a] for a in args.get("symmetry", [])]
    chain = Chain(mask, rmin, sym, args.get("build", "+z"), bool(args.get("overhang", False)))
    x = np.full(nvar, volfrac if objective == "perdida" else 0.5)
    ncon = 1 if objective == "perdida" else (1 + (1 if volfrac < 0.999 else 0))
    mma = MMA(nvar, ncon, move=0.1, asyinit=0.3)
    beta_steps = [1, 2, 4, 8]
    per = max(1, iters // len(beta_steps))
    faces = _faces_of_cells(g, fc)
    nu_ = fc.n
    # Δp = mean pressure of the cells behind the inlets − mean behind the outlets: a linear functional of x
    cvec = np.zeros(nu_ + g.np)
    for kind, sgnv in (("in", 1.0), ("out", -1.0)):
        cells = []
        for d in range(3):
            kji = np.nonzero(fc.status[d] == (4 if kind == "in" else 2))
            minus = g.cell((kji[0] - AX[d][0], kji[1] - AX[d][1], kji[2] - AX[d][2]), g.F)
            inside = tuple(np.where(minus, kji[a] - AX[d][a], kji[a]) for a in range(3))
            cells.append(g.pid[inside])
        cells = np.concatenate(cells)
        np.add.at(cvec, nu_ + cells, sgnv / len(cells))
    Qin = sum(abs(float(fc.value[d][(fc.status[d] == 4)].sum())) for d in range(3)) * h * h

    def physics(xv, need_grad=True):
        xg = np.zeros(g.shape)
        full = np.ones(g.np); full[dv] = xv
        xg[g.F] = full
        # the overhang filter acts on the solid: s = 1 − ρ
        sphys = chain.forward(np.where(g.F, 1 - xg, 0))
        rp = np.where(g.F, 1 - sphys, 0)
        rp[forced] = 1.0
        alpha = amax * q * (1 - rp) / (q + rp)
        dalpha = -amax * q * (1 + q) / (q + rp) ** 2
        S, b = _assemble(g, fc, rho_f, mu, None, alpha)
        s, S = _lu(S)
        xs = _solve(s, S, b)
        U, p = _unpack(g, fc, xs)
        dp = float(cvec @ xs)
        out = {"rp": rp, "U": U, "dp": dp, "xs": xs}
        if not need_grad:
            s.free_memory(everything=True)
            return out
        # dΔp/dρ = −μᵀ (∂S/∂ρ) x with S μ = c (S is symmetric for Stokes)
        mu_adj = _solve(s, S, cvec)
        grad_dp = np.zeros(g.shape).ravel()
        for r, ca, cb in faces:
            term = -mu_adj[r] * xs[r]
            for cc in (ca, cb):
                ok = cc >= 0
                np.add.at(grad_dp, cc[ok], 0.5 * term[ok] * dalpha.ravel()[cc[ok]])
        out["g_dp"] = grad_dp.reshape(g.shape)
        if objective == "termico":
            kc = k_s + (k_f - k_s) * rp
            E, rhsT, cond_faces, adv, ids = _energy_matrix(g, fc, U, kc, rc, heat_rows, heat_w, Qtot)
            from .flow import _lu_solve
            T = _lu_solve(E, rhsT)
            f = float(wobj @ T)
            lam = _lu_solve(E.T.tocsr(), wobj)
            gT = np.zeros(g.shape).ravel()
            # conductivity: λᵀ ∂E/∂k T, arithmetic mean on faces → half to each cell; then dk/dρ
            for ia, ib, fa, fb in cond_faces:
                term = (lam[ia] - lam[ib]) * (T[ia] - T[ib]) / h ** 2 * 0.5 * (k_f - k_s)
                np.add.at(gT, fa, -term); np.add.at(gT, fb, -term)
            # velocity: r_f = −∂(λᵀ E(u) T)/∂u_f, then S μ = r, df/dρ += −μᵀ ∂S/∂ρ x
            r = np.zeros(nu_ + g.np)
            for d, kji, im, ip, st in adv:
                u = U[d][kji]
                lm = np.where(im >= 0, lam[np.maximum(im, 0)], 0.0); lp = np.where(ip >= 0, lam[np.maximum(ip, 0)], 0.0)
                Tm = np.where(im >= 0, T[np.maximum(im, 0)], 0.0); Tp = np.where(ip >= 0, T[np.maximum(ip, 0)], 0.0)
                tin = fc.tin[d][kji]
                Tm = np.where((im < 0) & (st == 4), tin, Tm); Tp = np.where((ip < 0) & (st == 4), tin, Tp)
                Tup = np.where(u > 0, Tm, Tp)
                dGdu = rc / h * Tup * (lm - lp)
                uid = fc.uid[d][kji]
                okk = uid >= 0
                np.add.at(r, uid[okk], -dGdu[okk])
            mu2 = _solve(s, S, r)
            for rr, ca, cb in faces:
                term = -mu2[rr] * xs[rr]
                for cc in (ca, cb):
                    ok = cc >= 0
                    np.add.at(gT, cc[ok], 0.5 * term[ok] * dalpha.ravel()[cc[ok]])
            out.update({"T": T, "f": f, "g_T": gT.reshape(g.shape)})
        s.free_memory(everything=True)
        return out

    def to_x(gphys):
        """d/dρ_phys on the grid → d/d x (through ρ = 1 − s_phys(1 − x) and the forced cells)."""
        gp = np.where(forced, 0.0, gphys)
        # ρ = 1 − s_phys, s = 1 − x → dρ/dx = ds_phys/ds
        gs = chain.backward(-gp)
        return (-gs)[g.F][dv]

    if args.get("_fdcheck"):
        chain.beta = 1.0
        a = physics(x)
        rng = np.random.default_rng(0)
        for j in rng.choice(nvar, 3, replace=False):
            xh = x.copy(); xh[j] += 1e-4
            ah = physics(xh, need_grad=False) if objective == "perdida" else physics(xh)
            num = [(ah["dp"] - a["dp"]) / 1e-4] + ([(ah["f"] - a["f"]) / 1e-4] if objective == "termico" else [])
            ana = [to_x(a["g_dp"])[j]] + ([to_x(a["g_T"])[j]] if objective == "termico" else [])
            print("fd", j, num, ana, flush=True)

    hist, it, dp0, f0 = [], 0, None, None
    for it in range(1, iters + 1):
        chain.beta = float(beta_steps[min((it - 1) // per, len(beta_steps) - 1)])
        a = physics(x)
        V = float(a["rp"][g.F].mean())
        dV = to_x(np.where(g.F, 1.0 / g.np, 0.0))
        if dp0 is None:
            dp0 = abs(a["dp"]) or 1.0
        if objective == "perdida":
            obj, dobj = a["dp"] / dp0, to_x(a["g_dp"]) / dp0
            cons, dcons = [V / volfrac - 1], [dV / volfrac]
        else:
            if f0 is None:
                f0 = abs(a["f"]) or 1.0
            obj, dobj = a["f"] / f0, to_x(a["g_T"]) / f0
            lim = dp_lim if dp_lim > 0 else 2 * dp0
            cons, dcons = [a["dp"] / lim - 1], [to_x(a["g_dp"]) / lim]
            if volfrac < 0.999:
                cons.append(V / volfrac - 1); dcons.append(dV / volfrac)
        hist.append({"it": it, "obj": float(obj), "dp_pa": a["dp"], "fluid": V, "beta": chain.beta, **({"t_mean": a["f"]} if "f" in a else {})})
        if not np.all(np.isfinite(dobj)):
            raise ValueError(f"La optimización dejó de ser numéricamente estable en la iteración {it}")
        xn = mma.step(x, obj, dobj, np.array(cons), np.array(dcons))
        change = float(np.abs(xn - x).max())
        x = xn
        if live and (it % 2 == 0 or it == 1):
            tmp = live + ".tmp.npy"; np.save(tmp, np.where(g.F, a["rp"], 0).astype(np.float32)); os.replace(tmp, live)
        txt = f"Iteración {it}/{iters} · Δp {a['dp']:.4g} Pa · fluido {100 * V:.1f}%" + (f" · T media {a['f']:.2f} °C" if "f" in a else "")
        progress.report(txt, it / iters, live=live, every=0.0)
        if it > 2 * per and chain.beta >= beta_steps[-1] and change < 0.005:
            break
    a = physics(x, need_grad=objective == "termico")
    out_grid = np.where(g.F, a["rp"], 0).astype(np.float32)
    np.save(args["out"], out_grid)
    if live:
        tmp = live + ".tmp.npy"; np.save(tmp, out_grid); os.replace(tmp, live)
    res = {"iterations": it, "pressure_drop_pa": a["dp"], "initial_pressure_drop_pa": dp0, "fluid_fraction": float(a["rp"][g.F].mean()),
           "grayness": float((4 * a["rp"] * (1 - a["rp"]))[g.F].mean()), "flow_l_min": Qin * 60000, "cells": int(g.np),
           "history": hist, "seconds": time.time() - t0, "alpha_max": amax}
    if objective == "termico":
        res["mean_heated_temperature_c"] = a["f"]; res["max_temperature_c"] = float(a["T"].max())
    return res
