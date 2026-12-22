"""EVEREST's own CFD (tramo 6): steady incompressible laminar flow and conjugate heat transfer on a voxel grid.

Flow: finite volumes on a staggered (MAC) grid, velocities on the cell faces and pressure in the cells, second-order
viscous terms, first-order upwind convection, Picard iterations (Oseen linearisation) with the whole coupled system
solved at once (PARDISO, unsymmetric). Walls are no-slip at the cell faces between fluid and non-fluid cells. Inlets
have a uniform velocity (or flow rate) and temperature; outlets a fixed static pressure and zero normal gradient.
A Brinkman term α·u lets the same solver run with a density field (fluid topology optimisation, see fluidopt.py).

Heat: the energy equation in fluid and solid cells together (conjugate), conduction between cells with the harmonic
mean of the conductivities, upwind advection in the fluid, heat input on picked solid faces or in the solid volume,
convection to an ambient, fixed temperatures.

SI units inside (m, s, kg, Pa, W); geometry arrives in mm.
"""
import math
import time

import numpy as np
import scipy.sparse as sp
import scipy.sparse.linalg  # noqa: F401 (sp.linalg)
from scipy.spatial import cKDTree

from . import progress, solvers
from .io import read_tris, write_field
from .trace import span, traced

LIB = "EVEREST CFD (NumPy/SciPy)"
AX = np.eye(3, dtype=int)  # array axes: 0 = z, 1 = y, 2 = x


# ---------------------------------------------------------------- grid

class Grid:
    def __init__(self, fluid, solid, origin_mm, h_mm):
        self.F = fluid.astype(bool)                       # (nz, ny, nx)
        self.S = (solid.astype(bool) & ~self.F) if solid is not None else np.zeros_like(self.F)
        self.shape = self.F.shape
        self.o = np.asarray(origin_mm, float) / 1000      # m, (x, y, z)
        self.h = float(h_mm) / 1000
        self.pid = -np.ones(self.shape, dtype=np.int64)
        self.pid[self.F] = np.arange(int(self.F.sum()))
        self.np = int(self.F.sum())

    def face_shape(self, d):
        s = list(self.shape); s[d] += 1
        return tuple(s)

    def cell_center(self, kji):
        """Cell (k, j, i) arrays → points (n, 3) in m, (x, y, z)."""
        k, j, i = kji
        return self.o + (np.stack([i, j, k], axis=-1) + 0.5) * self.h

    def face_center(self, d, kji):
        k, j, i = kji
        c = np.stack([i, j, k], axis=-1).astype(float) + 0.5
        c[:, 2 - d] -= 0.5  # array axis d ↔ physical axis 2 − d
        return self.o + c * self.h

    def cell(self, kji, M):
        """Value of a cell mask at coordinates, False out of bounds."""
        k, j, i = kji
        ok = (k >= 0) & (k < self.shape[0]) & (j >= 0) & (j < self.shape[1]) & (i >= 0) & (i < self.shape[2])
        out = np.zeros(len(k), bool)
        out[ok] = M[k[ok], j[ok], i[ok]]
        return out


def _samples(tris, step):
    pts, nrm, area = [], [], []
    for a, b, c in tris:
        n = np.cross(b - a, c - a); A = np.linalg.norm(n) / 2
        if A <= 0:
            continue
        n /= 2 * A
        L = max(np.linalg.norm(b - a), np.linalg.norm(c - a), np.linalg.norm(c - b))
        m = max(1, int(math.ceil(L / step)))
        uv = [(u, v) for u in range(m) for v in range(m - u)]
        for u, v in uv:
            pts.append(a + (u + 1 / 3) / m * (b - a) + (v + 1 / 3) / m * (c - a))
        nrm += [n] * len(uv); area += [A / len(uv)] * len(uv)
    return np.array(pts).reshape(-1, 3), np.array(nrm).reshape(-1, 3), np.array(area)


# ---------------------------------------------------------------- boundary faces

class Faces:
    """Per axis d: status of every face. 0 none, 1 interior unknown, 2 outlet unknown, 3 wall, 4 inlet."""

    def __init__(self, g, inlets, outlets):
        self.g = g
        self.status, self.value, self.uid, self.pout, self.tin, self.cond = [], [], [], [], [], []
        self.n = 0
        pad = [(1, 1) if a == 0 else (0, 0) for a in range(3)]
        for d in range(3):
            P = np.pad(g.F, [(1, 1) if a == d else (0, 0) for a in range(3)])
            lo = np.take(P, np.arange(0, P.shape[d] - 1), axis=d)
            hi = np.take(P, np.arange(1, P.shape[d]), axis=d)
            st = np.zeros(g.face_shape(d), np.int8)
            st[lo & hi] = 1
            bnd = lo ^ hi
            st[bnd] = 3
            self.status.append(st)
            self.value.append(np.zeros(g.face_shape(d)))
            self.pout.append(np.zeros(g.face_shape(d)))
            self.tin.append(np.zeros(g.face_shape(d)))
            self.cond.append(-np.ones(g.face_shape(d), np.int32))
        self.areas = {}
        # boundary faces lying on a picked inlet/outlet face become inlets/outlets
        for kind, conds in (("in", inlets), ("out", outlets)):
            for ci, c in enumerate(conds):
                P, N, A = _samples(read_tris(c["tris"]) / 1000, g.h / 2)
                if len(P) == 0:
                    raise ValueError(f"«{c['name']}» no tiene caras")
                tree = cKDTree(P)
                hit = 0
                for d in range(3):
                    st = self.status[d]
                    kji = np.nonzero(st == 3)
                    if len(kji[0]) == 0:
                        continue
                    fc = g.face_center(d, kji)
                    dist, idx = tree.query(fc)
                    minus_fluid = g.cell((kji[0] - AX[d][0], kji[1] - AX[d][1], kji[2] - AX[d][2]), g.F)
                    nrm = np.zeros((len(fc), 3)); nrm[:, 2 - d] = np.where(minus_fluid, 1.0, -1.0)  # out of the fluid
                    ok = (dist < 0.75 * g.h) & (np.abs((N[idx] * nrm).sum(1)) > 0.6)
                    sel = tuple(x[ok] for x in kji)
                    hit += int(ok.sum())
                    if kind == "in":
                        st[sel] = 4
                        sign = np.where(minus_fluid[ok], 1.0, -1.0)
                        self.value[d][sel] = -sign  # unit inflow, scaled below
                        self.tin[d][sel] = float(c.get("value2", 20.0))
                    else:
                        st[sel] = 2
                        self.pout[d][sel] = float(c.get("value", 0.0))
                    self.cond[d][sel] = ci
                if hit == 0:
                    raise ValueError(f"«{c['name']}» no cae sobre una cara abierta del fluido: elige la tapa de entrada o salida del dominio fluido")
                self.areas[(kind, ci)] = hit * g.h * g.h
        # inlet speeds: m/s given, or a flow rate in l/min over the matched area
        for ci, c in enumerate(inlets):
            A = self.areas[("in", ci)]
            U = float(c["value"]) if c.get("dir", "velocidad") != "caudal" else float(c["value"]) / 60000 / A
            c["_U"] = U
            for d in range(3):
                m = (self.status[d] == 4) & (self.cond[d] == ci)
                self.value[d][m] *= U
        if not outlets:
            raise ValueError("Falta una salida (presión): sin ella la presión no queda definida")
        for d in range(3):
            u = -np.ones(g.face_shape(d), np.int64)
            m = (self.status[d] == 1) | (self.status[d] == 2)
            u[m] = self.n + np.arange(int(m.sum()))
            self.n += int(m.sum())
            self.uid.append(u)

    def get(self, d, kji, arr):
        k, j, i = kji
        s = arr[d].shape
        ok = (k >= 0) & (k < s[0]) & (j >= 0) & (j < s[1]) & (i >= 0) & (i < s[2])
        out = np.zeros(len(k), arr[d].dtype)
        out[ok] = arr[d][k[ok], j[ok], i[ok]]
        return out, ok


# ---------------------------------------------------------------- momentum + continuity

def _assemble(g, fc, rho, mu, Uold, alpha_cells):
    """Coupled Oseen system for the unknown face velocities and the cell pressures."""
    h = g.h
    nu_, npr = fc.n, g.np
    rows, cols, vals = [], [], []
    rhs = np.zeros(nu_ + npr)
    vis = mu / h ** 2
    for d in range(3):
        kji = np.nonzero(fc.uid[d] >= 0)
        r = fc.uid[d][kji]
        st_self = fc.status[d][kji]
        diag = np.zeros(len(r))
        # Brinkman: the mean of the two cells' α
        if alpha_cells is not None:
            am = np.zeros(len(r)); cnt = np.zeros(len(r))
            for sgn in (0, -1):
                c = (kji[0] + sgn * AX[d][0], kji[1] + sgn * AX[d][1], kji[2] + sgn * AX[d][2])
                ok = g.cell(c, g.F)
                am[ok] += alpha_cells[c[0][ok], c[1][ok], c[2][ok]]; cnt[ok] += 1
            diag += am / np.maximum(cnt, 1)
        for e in range(3):
            for s in (+1, -1):
                nb = (kji[0] + s * AX[e][0], kji[1] + s * AX[e][1], kji[2] + s * AX[e][2])
                st, ok = fc.get(d, nb, fc.status)
                uid, _ = fc.get(d, nb, fc.uid)
                val, _ = fc.get(d, nb, fc.value)
                # viscous
                unk = (st == 1) | (st == 2)
                dirich = (st == 3) | (st == 4)
                none = ~unk & ~dirich
                diag += np.where(unk | dirich, vis, 0.0)
                rows.append(r[unk]); cols.append(uid[unk]); vals.append(np.full(unk.sum(), -vis))
                rhs[r[dirich]] += vis * val[dirich]
                if e != d:
                    diag += np.where(none, 2 * vis, 0.0)           # no-slip wall at the cell face: ghost = −u
                elif e == d:
                    # beyond an outlet: zero normal gradient (nothing); a normal neighbour never lacks otherwise
                    pass
                # convection: side velocity from the previous iterate
                if Uold is None:
                    continue
                if e == d:
                    uo_self, _ = fc.get(d, kji, Uold)
                    uo_nb, _ = fc.get(d, nb, Uold)
                    uo_nb = np.where(none, uo_self, uo_nb)       # zero gradient past an outlet
                    vside = 0.5 * (uo_self + uo_nb)
                else:
                    cm = (kji[0] - AX[d][0], kji[1] - AX[d][1], kji[2] - AX[d][2])
                    cp = kji
                    off = 1 if s > 0 else 0
                    em = (cm[0] + off * AX[e][0], cm[1] + off * AX[e][1], cm[2] + off * AX[e][2])
                    ep = (cp[0] + off * AX[e][0], cp[1] + off * AX[e][1], cp[2] + off * AX[e][2])
                    a1, _ = fc.get(e, em, Uold); a2, _ = fc.get(e, ep, Uold)
                    vside = 0.5 * (a1 + a2)
                F = rho * vside / h * s                           # > 0: flow leaves through this side
                out = np.maximum(F, 0); inn = np.minimum(F, 0)    # inflow carries the neighbour's velocity
                diag += out
                rows.append(r[unk]); cols.append(uid[unk]); vals.append(inn[unk])
                rhs[r[dirich]] -= inn[dirich] * val[dirich]
                # inflow from beyond an outlet (backflow): zero gradient → the face's own velocity
                diag += np.where(none & (e == d), inn, 0.0)
        rows.append(r); cols.append(r); vals.append(diag)
        # pressure gradient: (p+ − p−)/h ; an outlet's outside cell has the outlet pressure
        for sgn, coef in ((0, 1.0 / h), (-1, -1.0 / h)):
            c = (kji[0] + sgn * AX[d][0], kji[1] + sgn * AX[d][1], kji[2] + sgn * AX[d][2])
            fl = g.cell(c, g.F)
            pid = np.where(fl, g.pid[np.clip(c[0], 0, g.shape[0] - 1), np.clip(c[1], 0, g.shape[1] - 1), np.clip(c[2], 0, g.shape[2] - 1)], -1)
            rows.append(r[fl]); cols.append(nu_ + pid[fl]); vals.append(np.full(fl.sum(), coef))
            # continuity (Gᵀ): the same coefficients transposed
            rows.append(nu_ + pid[fl]); cols.append(r[fl]); vals.append(np.full(fl.sum(), coef))
            po, _ = fc.get(d, kji, fc.pout)
            rhs[r[~fl]] -= coef * po[~fl]
    # Dirichlet faces in continuity: Gᵀ u_D on the right-hand side
    for d in range(3):
        kji = np.nonzero((fc.status[d] == 3) | (fc.status[d] == 4))
        val = fc.value[d][kji]
        for sgn, coef in ((0, 1.0 / g.h), (-1, -1.0 / g.h)):
            c = (kji[0] + sgn * AX[d][0], kji[1] + sgn * AX[d][1], kji[2] + sgn * AX[d][2])
            fl = g.cell(c, g.F)
            pid = g.pid[c[0][fl], c[1][fl], c[2][fl]]
            np.add.at(rhs, nu_ + pid, -coef * val[fl])
    A = sp.csr_matrix((np.concatenate(vals), (np.concatenate(rows), np.concatenate(cols))), shape=(nu_ + npr, nu_ + npr))
    return A, rhs


def _unpack(g, fc, x):
    U = []
    for d in range(3):
        a = fc.value[d].copy()
        a[fc.status[d] == 0] = 0
        m = fc.uid[d] >= 0
        a[m] = x[fc.uid[d][m]]
        U.append(a)
    p = np.zeros(g.shape)
    p[g.F] = x[fc.n:]
    return U, p


def _lu_solve(A, b):
    import pypardiso
    s = pypardiso.PyPardisoSolver(mtype=11)
    A = A.tocsr()
    try:
        x = np.asarray(s.solve(A, b))
    finally:
        s.free_memory(everything=True)
    # a perturbed pivot can spoil the answer of a nearly singular system: check it and fall back to SuperLU
    r = np.linalg.norm(A @ x - b) / max(np.linalg.norm(b), 1e-300)
    if not np.isfinite(r) or r > 1e-6:
        x = sp.linalg.spsolve(A.tocsc(), b)
    return x


@traced(LIB, "flujo laminar (Navier–Stokes acoplado, Picard)")
def solve_flow(g, fc, rho, mu, alpha_cells=None, picard=40, tol=1e-4, stokes=False, report=None):
    """Steady flow. Returns face velocities, cell pressure and the iteration history."""
    Uold, hist = None, []
    x = None
    for it in range(1 if stokes else picard):
        with span(solvers.LIB if solvers.HAVE_PARDISO else "SciPy", "sistema acoplado velocidad-presión"):
            A, b = _assemble(g, fc, rho, mu, None if stokes else Uold, alpha_cells)
            xn = _lu_solve(A, b) if solvers.HAVE_PARDISO else sp.linalg.spsolve(A.tocsc(), b)
        Un, p = _unpack(g, fc, xn)
        if Uold is not None:
            ch = max(np.abs(Un[d] - Uold[d]).max() for d in range(3)) / max(max(np.abs(Un[d]).max() for d in range(3)), 1e-30)
            hist.append(float(ch))
            # under-relaxed Picard: steadier for higher Reynolds numbers
            Un = [0.7 * Un[d] + 0.3 * Uold[d] for d in range(3)]
            if report:
                report(it, ch)
            if ch < tol:
                Uold = Un
                break
        Uold, x = Un, xn
    return Uold, p, hist


def cell_velocity(g, U):
    """Velocity at the cell centres (x, y, z components), m/s."""
    comps = []
    for d in range(3):
        a = U[d]
        comps.append(0.5 * (np.take(a, np.arange(0, a.shape[d] - 1), axis=d) + np.take(a, np.arange(1, a.shape[d]), axis=d)))
    return np.stack([comps[2], comps[1], comps[0]], axis=-1)  # (nz, ny, nx, 3) as x, y, z


# ---------------------------------------------------------------- energy (conjugate)

@traced(LIB, "energía (conducción y convección, conjugada)")
def solve_energy(g, fc, U, fluid, k_s, heat, rho, cp, k_f):
    """T in the fluid and solid cells. heat: list of (kind, cells kji, weights, value, value2)."""
    h = g.h
    D = g.F | g.S
    tid = -np.ones(g.shape, np.int64)
    tid[D] = np.arange(int(D.sum()))
    n = int(D.sum())
    kc = np.where(g.F, k_f, k_s)
    rows, cols, vals = [], [], []
    rhs = np.zeros(n)
    diag = np.zeros(n)
    cells = np.nonzero(D)
    me = tid[cells]
    rc = rho * cp
    for d in range(3):
        for s in (+1, -1):
            nb = (cells[0] + s * AX[d][0], cells[1] + s * AX[d][1], cells[2] + s * AX[d][2])
            ok = g.cell(nb, D)
            nbid = np.where(ok, tid[np.clip(nb[0], 0, g.shape[0] - 1), np.clip(nb[1], 0, g.shape[1] - 1), np.clip(nb[2], 0, g.shape[2] - 1)], -1)
            k1 = kc[cells]; k2 = np.where(ok, kc[np.clip(nb[0], 0, g.shape[0] - 1), np.clip(nb[1], 0, g.shape[1] - 1), np.clip(nb[2], 0, g.shape[2] - 1)], 1.0)
            kf = 2 * k1 * k2 / (k1 + k2)
            cnd = kf / h ** 2
            diag[ok] += cnd[ok]
            rows.append(me[ok]); cols.append(nbid[ok]); vals.append(-cnd[ok])
            # advection through this face (fluid cells): face velocity along +d at the face on side s
            fl = g.F[cells]
            fkji = (cells[0] + (1 if s > 0 else 0) * AX[d][0], cells[1] + (1 if s > 0 else 0) * AX[d][1], cells[2] + (1 if s > 0 else 0) * AX[d][2])
            uf, _ = fc.get(d, fkji, U)
            st, _ = fc.get(d, fkji, fc.status)
            F = rc * uf * s / h                                # > 0 leaves the cell
            out = np.maximum(F, 0) * fl
            inn = np.minimum(F, 0) * fl
            diag += out
            inner = ok & g.cell(nb, g.F)
            rows.append(me[inner]); cols.append(nbid[inner]); vals.append(inn[inner])
            tin, _ = fc.get(d, fkji, fc.tin)
            isin = (st == 4)
            rhs[isin & fl] -= inn[isin & fl] * tin[isin & fl]
    # heat input and boundary exchanges
    for kind, kji, w, value, value2 in heat:
        ids = tid[kji]
        if kind == "flujo":
            np.add.at(rhs, ids, value * w / h ** 3)
        elif kind == "volumen":
            np.add.at(rhs, ids, value * w / h ** 3)
        elif kind == "conveccion":
            coef = value * w / h ** 3                            # h·A / V
            np.add.at(diag, ids, coef); np.add.at(rhs, ids, coef * value2)
        elif kind == "temperatura":
            big = 1e4 * max(k_s, k_f) / h ** 2
            np.add.at(diag, ids, big * (w > 0)); np.add.at(rhs, ids, big * value * (w > 0))
    rows.append(me); cols.append(me); vals.append(diag)
    A = sp.csr_matrix((np.concatenate(vals), (np.concatenate(rows), np.concatenate(cols))), shape=(n, n))
    T = _lu_solve(A, rhs) if solvers.HAVE_PARDISO else sp.linalg.spsolve(A.tocsc(), rhs)
    out = np.full(g.shape, np.nan)
    out[D] = T
    return out


def _cells_near(g, tris_path, mask, kind):
    """Cells of a mask next to picked faces, with the share of the area each one carries."""
    P, N, A = _samples(read_tris(tris_path) / 1000, g.h / 2)
    kji = np.nonzero(mask)
    cen = g.cell_center(kji)
    tree = cKDTree(cen)
    d, idx = tree.query(P)
    ok = d < 1.2 * g.h
    if not ok.any():
        raise ValueError(f"Las caras de «{kind}» no tocan el sólido de la malla de cálculo")
    w = np.bincount(idx[ok], weights=A[ok] / 1e6 * 1e6, minlength=len(cen))  # m² per cell
    sel = w > 0
    return tuple(x[sel] for x in kji), w[sel] / 1.0


# ---------------------------------------------------------------- the study

def _node_values(g, cellvals, origin_mm, h_mm, mesh):
    """Cell values → mesh nodes: mean of the (valid) cells around each node."""
    p = mesh.p.T
    q = np.rint((p - np.asarray(origin_mm)) / h_mm).astype(int)  # node grid index (x, y, z)
    acc = np.zeros(len(p)); cnt = np.zeros(len(p))
    for dz in (0, -1):
        for dy in (0, -1):
            for dx in (0, -1):
                k, j, i = q[:, 2] + dz, q[:, 1] + dy, q[:, 0] + dx
                ok = (k >= 0) & (k < g.shape[0]) & (j >= 0) & (j < g.shape[1]) & (i >= 0) & (i < g.shape[2])
                v = np.full(len(p), np.nan)
                v[ok] = cellvals[k[ok], j[ok], i[ok]]
                good = np.isfinite(v)
                acc[good] += v[good]; cnt[good] += 1
    return np.where(cnt > 0, acc / np.maximum(cnt, 1), 0.0)


def study(args):
    """CFD study with EVEREST's solver: laminar flow, optionally with conjugate heat."""
    t0 = time.time()
    import meshio
    from .fea import mesh_voxels, _surface, _cells
    fluid = np.load(args["fluid"]).astype(bool)
    solid = np.load(args["solid"]).astype(bool) if args.get("solid") else None
    origin, hmm = args["origin"], float(args["h"])
    g = Grid(fluid, solid, origin, hmm)
    rho, mu, cp, kf = (float(args[k]) for k in ("fluid_rho", "fluid_mu", "fluid_cp", "fluid_k"))
    conds = args["conditions"]
    inlets = [c for c in conds if c["kind"] == "entrada"]
    outlets = [c for c in conds if c["kind"] == "salida"]
    if not inlets:
        raise ValueError("Falta una entrada")
    with span(LIB, "caras de entrada, salida y pared"):
        fc = Faces(g, inlets, outlets)
    n_unknowns = fc.n + g.np
    if n_unknowns > int(args.get("max_unknowns", 1_200_000)):
        raise ValueError(f"Malla de fluido demasiado grande para el solver propio ({n_unknowns:,} incógnitas): aumenta el tamaño de celda o usa OpenFOAM")

    def rep(it, ch):
        progress.report(f"Flujo: iteración {it + 1}, cambio {ch:.1e}", min(0.9, (it + 1) / 40))
    U, p, hist = solve_flow(g, fc, rho, mu, picard=int(args.get("iterations", 40)), report=rep)
    vc = cell_velocity(g, U)
    vmag = np.linalg.norm(vc, axis=-1)
    vmag[~g.F] = np.nan
    pc = np.where(g.F, p, np.nan)
    # inlets and outlets: area-averaged pressure, flow, Δp, Reynolds
    res_in, res_out = [], []
    for kind, lst, out in (("in", inlets, res_in), ("out", outlets, res_out)):
        for ci, c in enumerate(lst):
            q, pw, aw = 0.0, 0.0, 0.0
            for d in range(3):
                m = (fc.cond[d] == ci) & (fc.status[d] == (4 if kind == "in" else 2))
                kji = np.nonzero(m)
                if not len(kji[0]):
                    continue
                minus = g.cell((kji[0] - AX[d][0], kji[1] - AX[d][1], kji[2] - AX[d][2]), g.F)
                sign = np.where(minus, 1.0, -1.0)                       # outward normal along +d
                q += float((U[d][kji] * sign).sum()) * g.h ** 2       # m³/s out of the domain
                inside = tuple(np.where(minus, kji[a] - AX[d][a], kji[a]) for a in range(3))
                pw += float(p[inside].sum()); aw += len(kji[0])
            A = fc.areas[(kind, ci)]
            Dh = math.sqrt(4 * A / math.pi)
            out.append({"name": c["name"], "flow_l_min": abs(q) * 60000, "mean_pressure_pa": pw / max(aw, 1), "area_mm2": A * 1e6,
                        "velocity_m_s": abs(q) / A, "reynolds": rho * abs(q) / A * Dh / mu})
    p_out = np.mean([o["mean_pressure_pa"] for o in res_out])
    for r_ in res_in:
        r_["pressure_drop_pa"] = r_["mean_pressure_pa"] - p_out
    qin = sum(r_["flow_l_min"] for r_ in res_in)
    qout = sum(r_["flow_l_min"] for r_ in res_out)
    T = None
    heat_items, energy = [], {}
    if args.get("energy"):
        progress.report("Energía: temperaturas en el fluido y el sólido", 0.92)
        for c in conds:
            k = c["kind"]
            if k == "calor_volumen":
                if not g.S.any():
                    raise ValueError("«Calor generado» necesita el sólido (entrada «Sólido» del estudio)")
                kji = np.nonzero(g.S); w = np.full(len(kji[0]), 1.0 / len(kji[0]))
                heat_items.append(("volumen", kji, w, float(c["value"]), 0.0))
            elif k in ("flujo", "conveccion", "temperatura"):
                tgt = g.S if g.S.any() else g.F
                kji, wA = _cells_near(g, c["tris"], tgt, c["name"])
                if k == "flujo":
                    heat_items.append(("flujo", kji, wA / wA.sum(), float(c["value"]), 0.0))
                elif k == "conveccion":
                    heat_items.append(("conveccion", kji, wA, float(c["value"]), float(c.get("value2", 20.0))))
                else:
                    heat_items.append(("temperatura", kji, wA, float(c["value"]), 0.0))
        T = solve_energy(g, fc, U, g.F, float(args.get("solid_k", 0) or 1.0), heat_items, rho, cp, kf)
        # energy balance: what enters as heat vs what the fluid carries away
        q_in = sum(v for kind, _, _, v, _ in heat_items if kind in ("flujo", "volumen"))
        carried = 0.0
        for kind_, lst in (("in", inlets), ("out", outlets)):
            for ci, c in enumerate(lst):
                for d in range(3):
                    m = (fc.cond[d] == ci) & (fc.status[d] == (4 if kind_ == "in" else 2))
                    kji = np.nonzero(m)
                    if not len(kji[0]):
                        continue
                    minus = g.cell((kji[0] - AX[d][0], kji[1] - AX[d][1], kji[2] - AX[d][2]), g.F)
                    sign = np.where(minus, 1.0, -1.0)
                    flux = U[d][kji] * sign * g.h ** 2                      # out of the domain, m³/s
                    inside = tuple(np.where(minus, kji[a] - AX[d][a], kji[a]) for a in range(3))
                    Tf = fc.tin[d][kji] if kind_ == "in" else T[inside]
                    carried += float((rho * cp * flux * Tf).sum())
        tw, aw_ = 0.0, 0.0
        for d in range(3):
            kji = np.nonzero(fc.status[d] == 2)
            if not len(kji[0]):
                continue
            minus = g.cell((kji[0] - AX[d][0], kji[1] - AX[d][1], kji[2] - AX[d][2]), g.F)
            inside = tuple(np.where(minus, kji[a] - AX[d][a], kji[a]) for a in range(3))
            fl = np.abs(U[d][kji])
            tw += float((T[inside] * fl).sum()); aw_ += float(fl.sum())
        Tf_out = [tw / aw_] if aw_ > 0 else []
        energy = {"heat_in_w": q_in, "heat_carried_w": carried, "balance_pct": abs(carried - q_in) / max(abs(q_in), 1e-12) * 100 if q_in else None,
                  "max_temperature_c": float(np.nanmax(T)), "max_solid_temperature_c": float(np.nanmax(np.where(g.S, T, np.nan))) if g.S.any() else None,
                  "outlet_temperature_c": float(np.mean(Tf_out)) if Tf_out else None}
    # results on a hex mesh of the cells (fluid, and solid when there is one)
    D = g.F | g.S
    mesh = mesh_voxels(D, origin, hmm)
    fields = {"velocidad": _node_values(g, np.where(g.F, vmag, np.nan), origin, hmm, mesh),
              "presion": _node_values(g, pc, origin, hmm, mesh)}
    if T is not None:
        fields["temperatura"] = _node_values(g, T, origin, hmm, mesh)
    with span("meshio", "escribir resultados"):
        meshio.write(args["vtu"], meshio.Mesh(mesh.p.T, _cells(mesh), point_data=fields))
    write_field(args["field"], mesh.p.T, _surface(mesh), fields)
    vmax = float(np.nanmax(vmag))
    info = {"solver": "EVEREST CFD: volúmenes finitos en rejilla escalonada, Navier–Stokes acoplado (Picard) con PARDISO" + (", energía conjugada" if T is not None else ""),
            "element": "Celda cúbica (vóxel)", "elements": int(D.sum()), "fluid_cells": int(g.F.sum()), "solid_cells": int(g.S.sum()),
            "nodes": int(mesh.p.shape[1]), "dofs": int(n_unknowns), "h_mm": hmm, "quality_min": 1.0, "quality_mean": 1.0, "quality_bad_pct": 0.0,
            "mesh_ms": 0.0, "picard_iterations": len(hist) + 1, "picard_change": hist[-1] if hist else None, "total_ms": (time.time() - t0) * 1000,
            "mass_balance_pct": abs(qin - qout) / max(qin, 1e-30) * 100}
    warn = []
    if hist and hist[-1] > 1e-3:
        warn.append(f"El flujo no terminó de converger (cambio {hist[-1]:.1e}): sube las iteraciones o baja la velocidad; si el Reynolds es alto usa OpenFOAM con turbulencia")
    re_max = max((r_["reynolds"] for r_ in res_in), default=0)
    if re_max > 2300:
        warn.append(f"Reynolds {re_max:.0f} en la entrada: probablemente turbulento; el resultado laminar subestima la pérdida de carga (usa OpenFOAM k-ω SST)")
    cells_across = min((math.sqrt(r_["area_mm2"]) / hmm for r_ in res_in + res_out), default=0)
    if cells_across < 6:
        warn.append(f"Solo ≈{cells_across:.0f} celdas a lo ancho de la entrada/salida: la pérdida de carga es aproximada (mejor 8 o más; reduce el tamaño de celda)")
    return {"inlets": res_in, "outlets": res_out, "pressure_drop_pa": max((r_["pressure_drop_pa"] for r_ in res_in), default=0.0),
            "max_velocity_m_s": vmax, "flow_in_l_min": qin, "flow_out_l_min": qout, "energy": energy, "history": hist,
            "warnings": warn, "solver_card": info}
