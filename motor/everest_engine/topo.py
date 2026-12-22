"""Topology optimisation on a voxel grid of 8-node hexahedra (SIMP).

Chain from the design variables to the physical densities:
    x (design cells) → symmetry → density filter (cone, radius from the minimum member) → Heaviside projection
    (β continuation) → LPBF overhang filter along the build direction (Langelaar 2017) → keep regions forced solid.
Objectives:
    "rigidez": minimum weighted compliance of every load case, at a volume fraction (and, if given, under a stress
               and a displacement limit).
    "masa":    minimum volume under a stress limit (p-norm of the relaxed von Mises stress) and/or a displacement limit.
Every load case of the study shares one factorisation per iteration (one matrix, several right-hand sides).
Optimiser: MMA (Svanberg 1987), its dual solved with L-BFGS-B on the multipliers (artificial variables as a bound c).
"""
import json
import math
import os
import time

import numpy as np
import scipy.sparse as sp
from scipy import ndimage
from scipy.optimize import minimize
from scipy.spatial import cKDTree

from . import progress
from .io import read_tris
from .trace import span, traced

LIB = "NumPy/SciPy (código EVEREST en Python)"

# ---------------------------------------------------------------- element

_CORNERS = np.array([[0, 0, 0], [1, 0, 0], [1, 1, 0], [0, 1, 0], [0, 0, 1], [1, 0, 1], [1, 1, 1], [0, 1, 1]], dtype=float)


def _D(E, nu):
    lam = E * nu / ((1 + nu) * (1 - 2 * nu))
    mu = E / (2 * (1 + nu))
    D = np.zeros((6, 6))
    D[:3, :3] = lam
    D[np.arange(3), np.arange(3)] += 2 * mu
    D[3:, 3:] = np.eye(3) * mu
    return D


def _B(xi, h):
    """Strain-displacement matrix (6x24) of a cube of side h at the local point xi ∈ [0,1]³."""
    s = _CORNERS * 2 - 1  # corner signs
    p = xi * 2 - 1
    dN = np.zeros((8, 3))
    for a in range(8):
        f = [(1 + s[a, k] * p[k]) / 2 for k in range(3)]
        for k in range(3):
            g = s[a, k] / 2 * 2  # d/dxi of (1 + s p)/2 with p = 2xi−1
            o = [f[m] for m in range(3) if m != k]
            dN[a, k] = g * o[0] * o[1] / h
    B = np.zeros((6, 24))
    for a in range(8):
        dx, dy, dz = dN[a]
        c = 3 * a
        B[0, c] = dx; B[1, c + 1] = dy; B[2, c + 2] = dz
        B[3, c] = dy; B[3, c + 1] = dx
        B[4, c + 1] = dz; B[4, c + 2] = dy
        B[5, c] = dz; B[5, c + 2] = dx
    return B


def element(h, E, nu):
    """Stiffness (24x24) of a solid cube, the centroid B, and the von Mises quadratic form at the centroid."""
    D = _D(E, nu)
    g = np.array([0.5 - 0.5 / math.sqrt(3), 0.5 + 0.5 / math.sqrt(3)])
    K = np.zeros((24, 24))
    for a in g:
        for b in g:
            for c in g:
                B = _B(np.array([a, b, c]), h)
                K += B.T @ D @ B * (h ** 3 / 8)
    B0 = _B(np.array([0.5, 0.5, 0.5]), h)
    V = np.array([[1, -.5, -.5, 0, 0, 0], [-.5, 1, -.5, 0, 0, 0], [-.5, -.5, 1, 0, 0, 0],
                  [0, 0, 0, 3, 0, 0], [0, 0, 0, 0, 3, 0], [0, 0, 0, 0, 0, 3]])
    S = D @ B0
    return K, S.T @ V @ S


# ---------------------------------------------------------------- grid model

class Grid:
    def __init__(self, occ, origin, h):
        self.occ = occ  # 0 outside, 1 design, 2 keep
        self.shape = occ.shape
        self.origin = np.asarray(origin, dtype=float)
        self.h = float(h)
        nz, ny, nx = occ.shape
        act = np.argwhere(occ > 0)  # (k, j, i)
        self.cells = act
        self.ne = len(act)
        self.keep = occ[act[:, 0], act[:, 1], act[:, 2]] == 2
        # element node ids on the full node grid
        k, j, i = act[:, 0], act[:, 1], act[:, 2]
        NX, NY = nx + 1, ny + 1
        nid = lambda dk, dj, di: ((k + dk) * NY + (j + dj)) * NX + (i + di)
        en = np.stack([nid(int(c[2]), int(c[1]), int(c[0])) for c in _CORNERS], axis=1)
        used, inv = np.unique(en, return_inverse=True)
        self.edof_nodes = inv.reshape(-1, 8)
        self.nn = len(used)
        kk = used // (NX * NY); rem = used % (NX * NY); jj = rem // NX; ii = rem % NX
        self.xyz = self.origin + np.stack([ii, jj, kk], axis=1) * self.h
        self.edof = (3 * self.edof_nodes[:, :, None] + np.arange(3)).reshape(-1, 24)
        self.ndof = 3 * self.nn

    def centers(self):
        return self.origin + (self.cells[:, ::-1] + 0.5) * self.h

    def full(self, v, fill=0.0):
        g = np.full(self.shape, fill, dtype=float)
        g[self.cells[:, 0], self.cells[:, 1], self.cells[:, 2]] = v
        return g

    def take(self, g):
        return g[self.cells[:, 0], self.cells[:, 1], self.cells[:, 2]]


def _samples(tris, step):
    """Points spread over a triangle soup about `step` apart, with the area and normal each one stands for."""
    pts, area, nrm = [], [], []
    for t in tris:
        a, b, c = t
        n = np.cross(b - a, c - a)
        A = np.linalg.norm(n) / 2
        if A <= 0:
            continue
        n = n / (2 * A)
        L = max(np.linalg.norm(b - a), np.linalg.norm(c - a), np.linalg.norm(c - b))
        m = max(1, int(math.ceil(L / step)))
        uv = [(u, v) for u in range(m) for v in range(m - u)]
        for u, v in uv:
            w1, w2 = (u + 1 / 3) / m, (v + 1 / 3) / m
            pts.append(a + w1 * (b - a) + w2 * (c - a))
        area += [A / len(uv)] * len(uv)
        nrm += [n] * len(uv)
    return np.array(pts).reshape(-1, 3), np.array(area), np.array(nrm).reshape(-1, 3)


# ---------------------------------------------------------------- filters

class Chain:
    """x → xPhys and back (sensitivities)."""

    def __init__(self, g, rmin, sym, build, overhang):
        self.g = g
        mask = (g.occ > 0).astype(float)
        self.mask = mask
        r = int(math.ceil(rmin)) - 1 if rmin > 1 else 0
        o = np.arange(-r, r + 1)
        dz, dy, dx = np.meshgrid(o, o, o, indexing="ij")
        self.w = np.maximum(0.0, rmin - np.sqrt(dx ** 2 + dy ** 2 + dz ** 2))
        self.Ns = ndimage.correlate(mask, self.w, mode="constant")
        self.Ns[self.Ns == 0] = 1
        self.sym = sym  # list of axes 0 (z), 1 (y), 2 (x) mirrored about the grid centre
        self.build = build
        self.overhang = overhang
        self.beta, self.eta = 1.0, 0.5
        # LPBF filter: build axis first, increasing upwards
        ax = {"z": 0, "y": 1, "x": 2}[build[1]]
        self.ax, self.flip = ax, build[0] == "-"
        self.P, self.eps = 40.0, 1e-4
        self.Q = self.P + math.log(5) / math.log(0.5)

    def _symm(self, a):
        for ax in self.sym:
            a = 0.5 * (a + np.flip(a, axis=ax))
        return a

    def _to_build(self, a):
        a = np.moveaxis(a, self.ax, 0)
        return a[::-1] if self.flip else a

    def _from_build(self, a):
        a = a[::-1] if self.flip else a
        return np.moveaxis(a, 0, self.ax)

    @staticmethod
    def _cross(a):
        """Sum of a 2D layer over the cross stencil (the cell and its four in-plane neighbours)."""
        s = a.copy()
        s[1:] += a[:-1]; s[:-1] += a[1:]
        s[:, 1:] += a[:, :-1]; s[:, :-1] += a[:, 1:]
        return s

    def forward(self, xg):
        """xg: design values on the full grid (keep cells at 1, outside at 0). Returns xPhys on the grid."""
        g = self.g
        self.x0 = self._symm(xg) * self.mask
        self.xt = ndimage.correlate(self.x0, self.w, mode="constant") / self.Ns
        b, e = self.beta, self.eta
        den = math.tanh(b * e) + math.tanh(b * (1 - e))
        self.xb = (math.tanh(b * e) + np.tanh(b * (self.xt - e))) / den
        self.dxb = b * (1 - np.tanh(b * (self.xt - e)) ** 2) / den
        keep = g.occ == 2
        xb = np.where(keep, 1.0, self.xb) * self.mask
        self.xb_k = xb
        if self.overhang:
            L = self._to_build(xb)
            # the lowest design cell of each column rests on the plate (or on what lies below the design space)
            Mb = self._to_build(self.mask) > 0
            base = Mb.copy(); base[1:] &= ~Mb[:-1]
            self._base = base
            xp = np.empty_like(L)
            self._sig, self._xi = np.zeros_like(L), np.zeros_like(L)
            xp[0] = L[0]
            for i in range(1, L.shape[0]):
                sig = self._cross(xp[i - 1] ** self.P)
                sig = np.maximum(sig, 1e-300)
                xi = sig ** (1 / self.Q)
                self._sig[i], self._xi[i] = sig, xi
                d = L[i] - xi
                xp[i] = np.where(base[i], L[i], 0.5 * (L[i] + xi - np.sqrt(d * d + self.eps) + math.sqrt(self.eps)))
            self._L, self._xp = L, xp
            xphys = self._from_build(xp)
        else:
            xphys = xb
        xphys = np.where(keep, 1.0, xphys) * self.mask
        return np.clip(xphys, 0.0, 1.0)

    def backward(self, dphys):
        """d(·)/d xPhys on the grid → d(·)/d x on the grid."""
        keep = self.g.occ == 2
        d = np.where(keep, 0.0, dphys) * self.mask
        if self.overhang:
            lam = self._to_build(d).copy()
            L, xp = self._L, self._xp
            dL = np.zeros_like(L)
            for i in range(L.shape[0] - 1, 0, -1):
                xi = self._xi[i]
                q = np.sqrt((L[i] - xi) ** 2 + self.eps)
                dsx = np.where(self._base[i], 1.0, 0.5 * (1 - (L[i] - xi) / q))
                dsxi = np.where(self._base[i], 0.0, 0.5 * (1 + (L[i] - xi) / q))
                dL[i] = lam[i] * dsx
                gxi = lam[i] * dsxi * (1 / self.Q) * self._sig[i] ** (1 / self.Q - 1)
                lam[i - 1] += self._cross(gxi) * self.P * xp[i - 1] ** (self.P - 1)
            dL[0] = lam[0]
            d = self._from_build(dL)
        d = np.where(keep, 0.0, d)
        d = d * self.dxb
        d = ndimage.correlate(d / self.Ns, self.w, mode="constant") * self.mask
        return self._symm(d)


# ---------------------------------------------------------------- MMA

class MMA:
    def __init__(self, n, m, move=0.2, c=1000.0, asyinit=0.5):
        self.n, self.m, self.move, self.c, self.asyinit = n, m, move, c, asyinit
        self.k = 0
        self.xold1 = self.xold2 = None
        self.low = self.upp = None

    def step(self, x, f0, df0, g, dg):
        n, m = self.n, self.m
        xmin, xmax = 0.0, 1.0
        self.k += 1
        if self.k <= 2:
            self.low = x - self.asyinit * (xmax - xmin)
            self.upp = x + self.asyinit * (xmax - xmin)
        else:
            z = (x - self.xold1) * (self.xold1 - self.xold2)
            fac = np.where(z > 0, 1.2, np.where(z < 0, 0.7, 1.0))
            self.low = x - fac * (self.xold1 - self.low)
            self.upp = x + fac * (self.upp - self.xold1)
            self.low = np.clip(self.low, x - 10 * (xmax - xmin), x - 0.01 * (xmax - xmin))
            self.upp = np.clip(self.upp, x + 0.01 * (xmax - xmin), x + 10 * (xmax - xmin))
        low, upp = self.low, self.upp
        alpha = np.maximum.reduce([np.full(n, xmin), low + 0.1 * (x - low), x - self.move])
        beta = np.minimum.reduce([np.full(n, xmax), upp - 0.1 * (upp - x), x + self.move])
        ux2, xl2 = (upp - x) ** 2, (x - low) ** 2
        eps = 1e-5 / (xmax - xmin)

        def pq(df):
            p = ux2 * (1.001 * np.maximum(df, 0) + 0.001 * np.maximum(-df, 0) + eps)
            q = xl2 * (0.001 * np.maximum(df, 0) + 1.001 * np.maximum(-df, 0) + eps)
            return p, q

        p0, q0 = pq(df0)
        P = np.empty((m, n)); Q = np.empty((m, n))
        for i in range(m):
            P[i], Q[i] = pq(dg[i])
        b = (P / (upp - x)).sum(1) + (Q / (x - low)).sum(1) - g

        def xof(lam):
            pp = p0 + lam @ P
            qq = q0 + lam @ Q
            sp_, sq = np.sqrt(pp), np.sqrt(qq)
            xs = (sp_ * low + sq * upp) / (sp_ + sq)
            return np.clip(xs, alpha, beta), pp, qq

        def negdual(lam):
            xs, pp, qq = xof(lam)
            W = (pp / (upp - xs) + qq / (xs - low)).sum() - lam @ b
            grad = (P / (upp - xs)).sum(1) + (Q / (xs - low)).sum(1) - b
            return -W, -grad

        r = minimize(negdual, np.full(m, 1.0), jac=True, method="L-BFGS-B", bounds=[(0, self.c)] * m,
                     options={"maxiter": 200, "ftol": 1e-12, "gtol": 1e-10})
        xnew, _, _ = xof(r.x)
        self.xold2, self.xold1 = self.xold1 if self.xold1 is not None else x.copy(), x.copy()
        return xnew


# ---------------------------------------------------------------- optimisation

def _assembler(g, fixed):
    """Upper-triangle CSR pattern of the free dofs, and the map element entry → data slot."""
    free = np.setdiff1d(np.arange(g.ndof), fixed)
    ren = -np.ones(g.ndof, dtype=np.int64)
    ren[free] = np.arange(len(free))
    ed = ren[g.edof]  # (ne, 24)
    I = np.repeat(ed, 24, axis=1).ravel()
    J = np.tile(ed, (1, 24)).ravel()
    keep = (I >= 0) & (J >= 0) & (I <= J)
    nf = len(free)
    key = I[keep] * nf + J[keep]
    uniq, inv = np.unique(key, return_inverse=True)
    rows = uniq // nf
    cols = (uniq % nf).astype(np.int32)
    indptr = np.zeros(nf + 1, dtype=np.int64)
    np.add.at(indptr, rows + 1, 1)
    indptr = np.cumsum(indptr)
    return free, ren, keep, inv, (cols, indptr, nf)


def _stiffness(ke_flat, E_e, keep, inv, pattern):
    cols, indptr, nf = pattern
    w = (E_e[:, None] * ke_flat[None, :]).ravel()[keep]
    data = np.bincount(inv, weights=w, minlength=len(cols))
    return sp.csr_matrix((data, cols, indptr), shape=(nf, nf))


@traced(LIB, "optimización topológica (SIMP + MMA)")
def optimize(args):
    t0 = time.time()
    if os.environ.get("EVEREST_TOPO_DUMP"):
        json.dump(args, open(os.environ["EVEREST_TOPO_DUMP"], "w"))
    occ = np.load(args["grid"]).astype(np.uint8)
    g = Grid(occ, args["origin"], args["h"])
    if g.ne == 0:
        raise ValueError("El dominio de diseño está vacío")
    E0, nu = float(args["E"]), float(args["nu"])
    pen, Emin = 3.0, 1e-6
    KE, MVM = element(g.h, 1.0, nu)  # unit modulus; scaled per element
    ke_flat = KE.ravel()

    # conditions on the grid: each picked face lands on the nearest grid nodes
    tree = cKDTree(g.xyz)
    step = g.h / 2
    cond = {c["id"]: c for c in args["conditions"]}
    near_cache, keep_nodes = {}, set()

    def near(c):
        if c["id"] not in near_cache:
            P, A, N = _samples(read_tris(c["tris"]), step)
            if len(P) == 0:
                raise ValueError(f"«{c['name']}» no tiene caras")
            d, idx = tree.query(P)
            if np.min(d) > 1.5 * g.h:
                raise ValueError(f"«{c['name']}» queda fuera del dominio de diseño: la cara elegida no está sobre él")
            ok = d <= 1.5 * g.h
            near_cache[c["id"]] = (idx[ok], A[ok], N[ok])
        return near_cache[c["id"]]

    fixed = []
    for c in args["conditions"]:
        if c["kind"] in ("fijo", "rodillo"):
            idx, A, N = near(c)
            keep_nodes.update(idx.tolist())
            if c["kind"] == "fijo":
                fixed += [3 * idx, 3 * idx + 1, 3 * idx + 2]
            else:
                n = (A[:, None] * N * np.sign(N @ N[0])[:, None]).sum(0)
                k = int(np.argmax(np.abs(n)))
                fixed.append(3 * idx + k)
    if not fixed:
        raise ValueError("El estudio no tiene apoyos: la optimización necesita al menos un apoyo")
    fixed = np.unique(np.concatenate(fixed))
    warnings = []

    cases = args["cases"]
    F = np.zeros((g.ndof, len(cases)))
    for ci, case in enumerate(cases):
        for cid in case["conditions"]:
            c = cond[cid]
            if c["kind"] == "fuerza":
                idx, A, N = near(c)
                keep_nodes.update(idx.tolist())
                f = np.asarray(c["vector"], dtype=float)
                share = A / A.sum()
                for k in range(3):
                    np.add.at(F[:, ci], 3 * idx + k, f[k] * share)
            elif c["kind"] == "presion":
                idx, A, N = near(c)
                keep_nodes.update(idx.tolist())
                # the normals of the picked triangles point out of the part: pressure pushes in
                for k in range(3):
                    np.add.at(F[:, ci], 3 * idx + k, -float(c["value"]) * A * N[:, k])
            elif c["kind"] == "gravedad":
                warnings.append(f"«{c['name']}» (gravedad) no entra en la optimización: depende de la forma; la validación final sí la tiene en cuenta")
    if not np.any(F):
        raise ValueError("Ningún caso tiene cargas que la optimización pueda usar")

    # the cells around supports and loads stay solid (the faces must exist in the result)
    if args.get("keep_conditions", True) and keep_nodes:
        kn = np.zeros(g.nn, dtype=bool); kn[list(keep_nodes)] = True
        touch = kn[g.edof_nodes].any(1)
        occ2 = occ.copy()
        cc = g.cells[touch]
        kg = np.zeros(occ.shape, dtype=bool)
        kg[cc[:, 0], cc[:, 1], cc[:, 2]] = True
        # two cells deep: a single layer is thinner than what the final part and its validation mesh can resolve
        kg = ndimage.binary_dilation(kg) & (occ > 0)
        occ2[kg] = 2
        g.occ = occ2
        g.keep = g.take(occ2) == 2

    weights = np.array([float(c.get("weight", 1.0)) for c in cases])
    weights = weights / max(weights.sum(), 1e-30)
    free, ren, keepmask, inv, pattern = _assembler(g, fixed)
    Ff = F[free]
    fnorm = np.linalg.norm(F.reshape(-1, 3, F.shape[1]).sum(0), axis=0)

    objective = args.get("objective", "rigidez")
    volfrac = float(args.get("volume_fraction", 0.3))
    s_lim = float(args.get("stress_limit", 0) or 0)
    d_lim = float(args.get("displacement_limit", 0) or 0)
    if objective == "masa" and s_lim <= 0 and d_lim <= 0:
        raise ValueError("Minimizar masa necesita un límite de tensión o de desplazamiento")
    rmin = max(1.5, float(args.get("min_member", 0) or 0) / (2 * g.h) + 0.5)
    sym = [{"z": 0, "y": 1, "x": 2}[a] for a in args.get("symmetry", [])]
    chain = Chain(g, rmin, sym, args.get("build", "+z"), bool(args.get("overhang", True)))
    iters = int(args.get("iterations", 80))
    live = args.get("live")
    q_s, p_s = 0.5, 8.0

    dv = ~g.keep  # design variables: design cells that are not kept solid
    nvar = int(dv.sum())
    if nvar == 0:
        raise ValueError("No queda dominio libre para optimizar (todo son zonas a conservar)")
    x = np.full(nvar, volfrac if objective == "rigidez" else 1.0)
    m_con = (1 if objective == "rigidez" else 0) + (1 if s_lim > 0 else 0) + (len(cases) if d_lim > 0 else 0)
    # a stress limit is very non-linear (removing material raises the stress around it): smaller, steadier steps
    mma = MMA(nvar, max(m_con, 1), move=0.05 if s_lim > 0 else 0.2, asyinit=0.2 if s_lim > 0 else 0.5)
    beta_steps = [1, 2, 4, 8, 16]
    per = max(1, iters // len(beta_steps))
    hist, C0, s_scale = [], None, 1.0
    tfac = 0.0

    def analyse(xv):
        nonlocal tfac
        xg = g.full(_scatter(xv, dv))
        phys_g = chain.forward(xg)
        xp = g.take(phys_g)
        Ee = Emin + xp ** pen * (1 - Emin)
        t1 = time.time()
        K = _stiffness(ke_flat, E0 * Ee, keepmask, inv, pattern)
        from .solvers import SpdFactor
        try:
            fac = SpdFactor(K)
        except Exception:
            # a near-zero pivot (a cell hanging by a corner): a tiny spring on every dof is enough
            d = K.diagonal().mean() * 1e-9
            fac = SpdFactor(K + sp.identity(K.shape[0], format="csr") * d)
        Uf = fac.solve(Ff)
        Uf = Uf.reshape(len(free), -1)
        U = np.zeros((g.ndof, len(cases))); U[free] = Uf
        out = {"xp": xp, "phys_g": phys_g, "U": U}
        ue = U[g.edof]  # (ne, 24, nc)
        ce = np.einsum("eic,ij,ejc->ec", ue, KE, ue)  # u^T KE u per element (unit modulus)
        C = (E0 * Ee[:, None] * ce).sum(0)
        dC = -E0 * pen * xp[:, None] ** (pen - 1) * (1 - Emin) * ce  # (ne, nc)
        out["C"], out["dC"] = C, dC
        if s_lim > 0:
            vm2 = np.einsum("eic,ij,ejc->ec", ue, MVM, ue) * E0 ** 2
            vm = np.sqrt(np.maximum(vm2, 1e-30))
            xs = np.maximum(xp, 1e-4)
            s = (xs ** q_s)[:, None] * vm
            PN = (s ** p_s).sum() ** (1 / p_s)
            dPN_ds = PN ** (1 - p_s) * s ** (p_s - 1)
            d_exp = (dPN_ds * q_s * (xs ** (q_s - 1))[:, None] * vm).sum(1)
            # adjoint: K λ = ∂PN/∂u
            gu = (dPN_ds * (xs ** q_s)[:, None] / vm)[:, None, :] * np.einsum("ij,ejc->eic", MVM, ue) * E0 ** 2
            R = np.zeros((g.ndof, len(cases)))
            for c in range(len(cases)):
                np.add.at(R[:, c], g.edof.ravel(), gu[:, :, c].ravel())
            Lf = fac.solve(R[free]).reshape(len(free), -1)
            Lm = np.zeros_like(R); Lm[free] = Lf
            le = Lm[g.edof]
            d_imp = -(E0 * pen * xp ** (pen - 1) * (1 - Emin))[:, None] * np.einsum("eic,ij,ejc->ec", le, KE, ue)
            out["PN"], out["dPN"], out["s_max"] = PN, d_exp + d_imp.sum(1), float(s.max())
            out["vm"] = vm
        fac.free()
        tfac += time.time() - t1
        return out

    def to_x(d_phys_e):
        """Sensitivity on the elements' physical density → on the design variables."""
        return g.take(chain.backward(g.full(d_phys_e)))[dv]

    change, it = 1.0, 0
    nact = g.ne
    for it in range(1, iters + 1):
        chain.beta = float(beta_steps[min((it - 1) // per, len(beta_steps) - 1)])
        a = analyse(x)
        xp = a["xp"]
        V = xp.mean()
        dV = to_x(np.full(nact, 1.0 / nact))
        cons, dcons = [], []
        Cw = float((weights * a["C"]).sum())
        if C0 is None:
            C0 = Cw
        if objective == "rigidez":
            f0, df0 = Cw / C0, to_x((a["dC"] * weights).sum(1)) / C0
            cons.append(V / volfrac - 1); dcons.append(dV / volfrac)
        else:
            f0, df0 = V, dV
        if s_lim > 0:
            # p-norm → max: scale by the last ratio between the real peak and the norm
            s_scale = 0.5 * s_scale + 0.5 * (a["s_max"] / a["PN"]) if it > 1 else a["s_max"] / a["PN"]
            cons.append(s_scale * a["PN"] / s_lim - 1); dcons.append(to_x(s_scale * a["dPN"]) / s_lim)
        if d_lim > 0:
            for c in range(len(cases)):
                if fnorm[c] > 0:
                    # mean displacement of the loads along themselves: compliance / |F|
                    cons.append(a["C"][c] / fnorm[c] / d_lim - 1); dcons.append(to_x(a["dC"][:, c]) / fnorm[c] / d_lim)
        if not cons:
            cons, dcons = [-1.0], [np.zeros(nvar)]
        if args.get("_fdcheck") and it == 1:
            rng = np.random.default_rng(0)
            for j in rng.choice(nvar, 4, replace=False):
                xh = x.copy(); xh[j] += 1e-4
                ah = analyse(xh)
                num = [(ah["PN"] - a["PN"]) / 1e-4 if s_lim > 0 else 0, ((weights * ah["C"]).sum() - Cw) / 1e-4]
                ana = [to_x(a["dPN"])[j] if s_lim > 0 else 0, to_x((a["dC"] * weights).sum(1))[j]]
                print("fd", j, num, ana, flush=True)
        hist.append({"it": it, "obj": float(f0), "vol": float(V), "compliance": float(Cw), "beta": chain.beta,
                     "cons": [float(c) for c in cons]})
        if not (np.all(np.isfinite(df0)) and np.all(np.isfinite(dcons))):
            raise ValueError(f"La optimización dejó de ser numéricamente estable en la iteración {it}")
        xn = mma.step(x, f0, df0, np.array(cons), np.array(dcons))
        change = float(np.abs(xn - x).max())
        x = xn
        if live and (it % 2 == 0 or it == 1):
            tmp = live + ".tmp.npy"
            np.save(tmp, a["phys_g"].astype(np.float32))
            os.replace(tmp, live)
        txt = f"Iteración {it}/{iters} · volumen {100 * V:.1f}% · objetivo {f0:.4g}" + (f" · β {chain.beta:g}" if chain.beta > 1 else "")
        progress.report(txt, it / iters, live=live if live else None, every=0.0)
        if it > 2 * per and chain.beta >= beta_steps[-1] and change < 0.005:
            break

    a = analyse(x)
    xp, phys_g = a["xp"], a["phys_g"]
    np.save(args["out"], phys_g.astype(np.float32))
    if live:
        tmp = live + ".tmp.npy"; np.save(tmp, phys_g.astype(np.float32)); os.replace(tmp, live)
    # the cut that keeps every support and load joined: 0.5 unless the grey left in the field breaks a load path
    keep_g = g.occ == 2
    thr = None
    for t in np.arange(0.5, 0.14, -0.05):
        lab, n = ndimage.label(phys_g > t)
        ids = np.unique(lab[keep_g])
        if len(ids) == 1 and ids[0] > 0:
            thr = float(t)
            break
    # how much the overhang filter had to take away (0 when everything printable is already supported)
    unsupported = float(np.abs(g.take(chain.xb_k) - xp).sum() / max(xp.sum(), 1e-9))
    U = a["U"]
    disp = np.linalg.norm(U.reshape(-1, 3, U.shape[1]), axis=1).max(0)
    res = {
        "iterations": it, "elements": int(g.ne), "design_cells": int(nvar), "dofs": int(len(free)), "h_mm": g.h,
        "volume_fraction": float(xp.mean()), "solid_fraction": float((xp > 0.5).mean()),
        "grayness": float((4 * xp * (1 - xp)).mean()),
        "compliance_nmm": [float(c) for c in a["C"]], "max_displacement_mm": [float(d) for d in disp],
        "unsupported_removed": unsupported, "threshold": thr if thr is not None else 0.5, "connected": thr is not None, "filter_radius_cells": rmin, "beta": chain.beta,
        "history": hist, "seconds": time.time() - t0, "solver_seconds": tfac, "warnings": warnings,
        "solver": "PARDISO (Intel MKL), SIMP p=3, filtro de densidad + proyección Heaviside, MMA",
    }
    if s_lim > 0:
        res["max_stress_mpa"] = a["s_max"]
    return res


def _scatter(xv, dv):
    full = np.ones(len(dv))
    full[dv] = xv
    return full
