"""Catmull-Clark surfaces fitted inside a one-sided band around a reference body.

The control mesh is a closed quadrilateral mesh. Its limit surface is written as one bicubic Bézier patch per face
(Loop & Schaefer): exact, with continuous curvature, wherever the four corners of a face have four neighbours, and tangent
at the special corners. Every Bézier point is a linear combination of control points, so fitting is a sequence of sparse
linear solves: the smoothest surface whose samples stay between the reference and the allowance outside it.
"""
import numpy as np
import scipy.sparse as sp
from scipy.sparse.linalg import splu


def topology(Q, nv):
    """Per half-edge (face f, side i: from corner i to i+1): the face on the other side and its side number."""
    a, b = Q.ravel(), np.roll(Q, -1, 1).ravel()
    key, rev = a.astype(np.int64) * nv + b, b.astype(np.int64) * nv + a
    o = np.argsort(key)
    pos = np.searchsorted(key[o], rev)
    if (pos >= len(key)).any() or (key[o][pos] != rev).any() or len(np.unique(key)) != len(key):
        raise ValueError("La malla de control no es una superficie cerrada")
    return o[pos]  # twin half-edge = 4·face + side


def bezier_matrix(Q, nv):
    """Sparse matrix (16·faces × vertices): Bézier point [f, i, j] from the control points. Also the valence."""
    nf = len(Q)
    twin = topology(Q, nv)
    val = np.bincount(Q.ravel(), minlength=nv)
    F = np.arange(nf)
    # interior points: one per corner k
    n = val[Q].astype(float)
    rows, cols, dat = [], [], []
    for k in range(4):
        r = 4 * F + k
        w = 1 / (n[:, k] + 5)
        for j, c in ((0, n[:, k]), (1, 2.0), (3, 2.0), (2, 1.0)):
            rows.append(r)
            cols.append(Q[:, (k + j) % 4])
            dat.append(c * w)
    I = sp.csr_matrix((np.concatenate(dat), (np.concatenate(rows), np.concatenate(cols))), (4 * nf, nv))
    # corners: average of the interior points around the vertex
    V = sp.csr_matrix((1 / val[Q.ravel()], (Q.ravel(), np.arange(4 * nf))), (nv, 4 * nf)) @ I
    # edge points: next to corner k towards k+1 (side k) and towards k-1 (side k-1): average with the other face
    he = np.arange(4 * nf)
    f, s = he // 4, he % 4
    tf, ts = twin // 4, twin % 4
    pick = lambda idx: sp.csr_matrix((np.ones(len(idx)), (np.arange(len(idx)), idx)), (len(idx), 4 * nf))
    start = 0.5 * (pick(4 * f + s) + pick(4 * tf + (ts + 1) % 4)) @ I        # near corner s
    end = 0.5 * (pick(4 * f + (s + 1) % 4) + pick(4 * tf + ts)) @ I          # near corner s+1
    # tangent plane at the special vertices: edge points around them moved onto the limit tangent plane
    sel_corner = lambda k: V[Q[:, k]]
    B = [[None] * 4 for _ in range(4)]
    # corners: (0,0)=0 (3,0)=1 (3,3)=2 (0,3)=3
    B[0][0], B[3][0], B[3][3], B[0][3] = (sel_corner(k) for k in range(4))
    B[1][1], B[2][1], B[2][2], B[1][2] = (I[4 * F + k] for k in range(4))
    st, en = (lambda k: start[4 * F + k]), (lambda k: end[4 * F + k])
    B[1][0], B[2][0] = st(0), en(0)
    B[3][1], B[3][2] = st(1), en(1)
    B[2][3], B[1][3] = st(2), en(2)
    B[0][2], B[0][1] = st(3), en(3)
    M = sp.vstack([B[i][j] for i in range(4) for j in range(4)]).tocsr()
    order = (np.arange(16)[None, :] * nf + F[:, None]).ravel()
    return M[order], val, twin


def bern(t):
    return np.stack([(1 - t) ** 3, 3 * t * (1 - t) ** 2, 3 * t * t * (1 - t), t ** 3], -1)


def dbern(t):
    return np.stack([-3 * (1 - t) ** 2, 3 * (1 - t) ** 2 - 6 * t * (1 - t), 6 * t * (1 - t) - 3 * t * t, 3 * t * t], -1)


def ddbern(t):
    return np.stack([6 * (1 - t), -12 * (1 - t) + 6 * t, 6 * (1 - t) - 12 * t, 6 * t], -1)


def dddbern(t):
    return np.tile(np.array([-6.0, 18.0, -18.0, 6.0]), (len(t), 1))


def sampler(nf, U, V):
    """Block matrix applying the same 16-point rows (k × 16) to every patch."""
    W = np.einsum("ki,kj->kij", U, V).reshape(-1, 16)
    return sp.kron(sp.identity(nf, format="csr"), sp.csr_matrix(W), format="csr")


def grid(n, ends=False):
    t = np.linspace(0, 1, n) if ends else (np.arange(n) + 0.5) / n
    u, v = np.meshgrid(t, t, indexing="ij")
    return u.ravel(), v.ravel()


def fairness(M, nf):
    """Bending (second derivatives) plus variation of curvature (third derivatives), over every patch."""
    u, v = grid(3)
    E = 0
    for a, b, w in ((ddbern, bern, 1.0), (dbern, dbern, 2.0), (bern, ddbern, 1.0), (dddbern, bern, 0.15), (ddbern, dbern, 0.45), (dbern, ddbern, 0.45), (bern, dddbern, 0.15)):
        X = sampler(nf, a(u), b(v)) @ M
        E = E + w / len(u) * (X.T @ X)
    return E.tocsc()


def normals(P, u, v):
    nf = len(P)
    a, b = np.einsum("ki,kj,fijc->fkc", dbern(u), bern(v), P), np.einsum("ki,kj,fijc->fkc", bern(u), dbern(v), P)
    n = np.cross(a, b)
    return n / np.maximum(np.linalg.norm(n, axis=2), 1e-12)[:, :, None]


def _solve(A, b):
    from .solvers import use_pardiso, spd_solve
    if use_pardiso(A.shape[0]):
        x = spd_solve(A, b)
        if np.isfinite(x).all() and np.linalg.norm(A @ x - b) < 1e-5 * (np.linalg.norm(b) + 1e-12):
            return x
    return splu(A.tocsc()).solve(b)


def even_out(V, Q, field, size, rounds=20):
    """Control mesh onto the reference surface, evened by sliding on it."""
    def nrm():
        fn = np.cross(V[Q[:, 2]] - V[Q[:, 0]], V[Q[:, 3]] - V[Q[:, 1]])
        N = np.zeros_like(V)
        for k in range(4):
            np.add.at(N, Q[:, k], fn)
        return N / np.maximum(np.linalg.norm(N, axis=1), 1e-12)[:, None]
    cnt = np.bincount(Q.ravel(), minlength=len(V))[:, None]
    for r in range(rounds):
        n = nrm()
        acc = np.zeros_like(V)
        c = V[Q].mean(1)
        for k in range(4):
            np.add.at(acc, Q[:, k], c)
        step = acc / cnt - V
        step -= (step * n).sum(1)[:, None] * n
        V = V + 0.6 * step
        d, g = field(V), _unit(field.grad(V))
        ok = (g * n).sum(1) > 0.2       # past the middle of a thin wall the nearest surface is the wrong one
        g[~ok] = n[~ok]
        V = V - (np.clip(d, -0.25 * size, 0.25 * size) * np.where(ok, 1, -1))[:, None] * g
    return V


def _unit(g):
    return g / np.maximum(np.linalg.norm(g, axis=1), 1e-9)[:, None]


def fit(C, Q, field, lo, hi, iters=45, tick=None, log=None, up=1.7, down=0.7, wmax=3e4, best=False):
    """Control points of the smoothest surface whose samples s satisfy lo <= field(s) <= hi (field = distance, mm).
    lo and hi may depend on the point: functions of xyz. best: return the closest iterate instead of the last one; where the
    patch is coarse for the shape, the growing weights can end up folding a surface that was fine a few rounds earlier."""
    M, val, twin = bezier_matrix(Q, len(C))
    nf, n = len(Q), len(C)
    u, v = grid(5, ends=True)
    S = (sampler(nf, bern(u), bern(v)) @ M).tocsr()
    Du, Dv = (sampler(nf, dbern(u), bern(v)) @ M).tocsr(), (sampler(nf, bern(u), dbern(v)) @ M).tocsr()
    K = fairness(M, nf)
    size = np.sqrt(np.median(np.linalg.norm(np.cross(C[Q[:, 2]] - C[Q[:, 0]], C[Q[:, 3]] - C[Q[:, 1]]), axis=1) / 2))
    K3 = sp.block_diag([K + 0.02 * sp.identity(n)] * 3).tocsr()
    w = np.zeros(S.shape[0])
    calm, top = 0, None
    for it in range(iters):
        X = S @ C
        d, g = field(X), _unit(field.grad(X))
        nn = _unit(np.cross(Du @ C, Dv @ C))
        wrong = (g * nn).sum(1) < -0.2
        g[wrong], d[wrong] = nn[wrong], -np.abs(d[wrong]) - 0.1 * size
        l, h = lo(X), hi(X)
        under, over = d < l, d > h
        act = under | over
        if best and it > 6:
            e = float(np.maximum(l - d, d - h).max())
            if top is None or e < top[0]:
                top = (e, C)
        w = np.where(act, np.minimum(np.maximum(w, 4.0) * up, wmax), w * down)
        k = np.flatnonzero(w > 0.05)
        t = np.where(under, l, h)
        rd = np.clip(np.where(act, t - d, 0.0)[k], -0.4 * size, 0.4 * size)
        Sk = S[k]
        G = sp.hstack([Sk.multiply(g[k][:, [c]]) for c in range(3)]).tocsr()
        A = K3 + G.T @ (G.multiply(w[k][:, None])).tocsr()
        b = -np.concatenate([K @ C[:, c] for c in range(3)]) + G.T @ (w[k] * rd)
        step = _solve(A.tocsr(), b).reshape(3, -1).T
        ln = np.linalg.norm(step, axis=1)
        C = C + step * np.minimum(1, 0.35 * size / np.maximum(ln, 1e-12))[:, None]
        if log and it % 10 == 9:
            Y = S @ C
            e = field(Y)
            log(it + 1, float(sum(C[:, c] @ (K @ C[:, c]) for c in range(3))), float((e < l).mean()), float((l - e).max()), float(ln.max()))
        if tick:
            tick(it / iters)
        calm = calm + 1 if act.mean() < 2e-3 and np.percentile(ln, 99) < 0.01 * size else 0
        if it > 12 and calm >= 2:
            break
    if top is not None:
        X = S @ C
        d = field(X)
        g, nn = _unit(field.grad(X)), _unit(np.cross(Du @ C, Dv @ C))
        d = np.where((g * nn).sum(1) < -0.2, -np.abs(d) - 0.1 * size, d)
        if float(np.maximum(lo(X) - d, d - hi(X)).max()) > top[0]:
            C = top[1]
    return C, M, val, it + 1


# ---- special vertices: degree 5 patches that meet their neighbours in tangency ----

def _bern5(t):
    c = np.array([1, 5, 10, 10, 5, 1.0])
    return np.stack([c[i] * t ** i * (1 - t) ** (5 - i) for i in range(6)], -1)


def _dbern5(t):
    c = np.array([1, 4, 6, 4, 1.0])
    b4 = np.stack([c[i] * t ** i * (1 - t) ** (4 - i) for i in range(5)], -1)
    d = np.zeros((len(t), 6))
    d[:, 1:] += 5 * b4
    d[:, :-1] -= 5 * b4
    return d


def _elevate():
    """Bézier degree 3 → 5 (6 × 4)."""
    def up(n):
        m = np.zeros((n + 2, n + 1))
        for i in range(n + 1):
            m[i, i] = 1 - i / (n + 1)
            m[i + 1, i] = (i + 1) / (n + 1)
        return m
    return up(4) @ up(3)


def _side(k, t, B, D):
    """Rows over a patch's control points along side k (from corner k to k+1): derivative along it and into the patch."""
    o, z = np.ones_like(t), np.zeros_like(t)
    if k == 0:
        return np.einsum("ki,kj->kij", D(t), B(z)), np.einsum("ki,kj->kij", B(t), D(z))
    if k == 1:
        return np.einsum("ki,kj->kij", B(o), D(t)), -np.einsum("ki,kj->kij", D(o), B(t))
    if k == 2:
        return -np.einsum("ki,kj->kij", D(1 - t), B(o)), -np.einsum("ki,kj->kij", B(1 - t), D(o))
    return -np.einsum("ki,kj->kij", B(z), D(1 - t)), np.einsum("ki,kj->kij", D(z), B(1 - t))


def polish(P, Q, nv):
    """Degree 3 patches P (f×4×4×3) → list of control nets: untouched where all corners are regular, degree 5 around the
    special vertices, moved the least that makes neighbours share the normal along their edges."""
    twin, val = topology(Q, nv), np.bincount(Q.ravel(), minlength=nv)
    P = P.copy()
    odd = val[Q] != 4
    corner = [(0, 0), (3, 0), (3, 3), (0, 3)]
    nxt = [(1, 0), (3, 1), (2, 3), (0, 2)]      # towards the next corner
    prv = [(0, 1), (2, 0), (3, 2), (1, 3)]      # towards the previous one
    # edge points around a special vertex into one plane
    N = np.zeros((nv, 3))
    for k in range(4):
        c = P[:, corner[k][0], corner[k][1]]
        np.add.at(N, Q[:, k], np.cross(P[:, nxt[k][0], nxt[k][1]] - c, P[:, prv[k][0], prv[k][1]] - c))
    N /= np.maximum(np.linalg.norm(N, axis=1), 1e-12)[:, None]
    for k in range(4):
        f = odd[:, k]
        n, c = N[Q[f, k]], P[f, corner[k][0], corner[k][1]]
        for i, j in (nxt[k], prv[k]):
            e = P[f, i, j]
            P[f, i, j] = e - ((e - c) * n).sum(1)[:, None] * n
    bad = odd.any(1)
    t = np.linspace(0, 1, 9)
    along, into = zip(*(_side(k, t, bern, dbern) for k in range(4)))
    T = np.stack([np.einsum("kij,fijc->fkc", along[k], P) for k in range(4)], 1)     # face, side, sample
    I = np.stack([np.einsum("kij,fijc->fkc", into[k], P) for k in range(4)], 1)
    nn = np.cross(T, I)
    nn /= np.maximum(np.linalg.norm(nn, axis=-1), 1e-12)[..., None]
    tf, ts = (twin // 4).reshape(-1, 4), (twin % 4).reshape(-1, 4)
    other = nn[tf, ts][:, :, ::-1]
    # the normal both will have: the regular neighbour's own, or the mean of the two, square to the edge
    m = np.where(bad[tf][:, :, None, None], nn + other, other)
    e = T / np.maximum(np.linalg.norm(T, axis=-1), 1e-12)[..., None]
    m = m - (m * e).sum(-1)[..., None] * e
    m /= np.maximum(np.linalg.norm(m, axis=-1), 1e-12)[..., None]
    U = _elevate()
    inner = [(i, j) for i in range(1, 5) for j in range(1, 5)]
    ii = np.array([i * 6 + j for i, j in inner])
    rows5 = [_side(k, t, _bern5, _dbern5)[1].reshape(len(t), 36) for k in range(4)]
    R = np.concatenate(rows5)                                   # 36 samples × 36 points
    out = [P[f] for f in range(len(P))]
    L = np.zeros((16, 16))                                      # keep the change smooth over the inner points
    for a, (i, j) in enumerate(inner):
        for b, (p, q) in enumerate(inner):
            if abs(i - p) + abs(j - q) == 1:
                L[a, a] += 1
                L[a, b] -= 1
    reg = sp.block_diag([sp.csr_matrix(L.T @ L * 0.05 + np.eye(16) * 0.02)] * 3).toarray()
    for f in np.flatnonzero(bad):
        G = np.einsum("ia,jb,abc->ijc", U, U, P[f]).reshape(36, 3)
        n = m[f].reshape(-1, 3)
        r = -np.einsum("kc,kc->k", R @ G, n)
        A = np.concatenate([R[:, ii] * n[:, [c]] for c in range(3)], 1)
        x = np.linalg.solve(A.T @ A * 200 + reg, A.T @ r * 200)
        G[ii] += x.reshape(3, 16).T
        out[f] = G.reshape(6, 6, 3)
    return out


def edge_angles(nets, Q, nv, samples=5):
    """Angle between neighbouring patches (degrees), the largest over some points of every edge; and the two faces."""
    twin = topology(Q, nv)
    t = (np.arange(samples) + 0.5) / samples
    nn = np.zeros((len(Q), 4, samples, 3))
    deg = np.array([len(p) for p in nets])
    for d, B, D in ((4, bern, dbern), (6, _bern5, _dbern5)):
        f = np.flatnonzero(deg == d)
        if len(f) == 0:
            continue
        P = np.stack([nets[i] for i in f])
        for k in range(4):
            a, b = _side(k, t, B, D)
            n = np.cross(np.einsum("kij,fijc->fkc", a, P), np.einsum("kij,fijc->fkc", b, P))
            nn[f, k] = n / np.maximum(np.linalg.norm(n, axis=-1), 1e-12)[..., None]
    he = np.flatnonzero(np.arange(len(twin)) < twin)
    a, b = nn[he // 4, he % 4], nn[twin[he] // 4, twin[he] % 4][:, ::-1]
    ang = np.degrees(np.arccos(np.clip((a * b).sum(-1), -1, 1))).max(1)
    return ang, np.stack([he // 4, twin[he] // 4], 1)


def points(nets, n=7):
    u, v = grid(n, ends=True)
    X = np.zeros((len(nets), len(u), 3))
    deg = np.array([len(p) for p in nets])
    for d, B in ((4, bern), (6, _bern5)):
        f = np.flatnonzero(deg == d)
        if len(f):
            X[f] = np.einsum("ki,kj,fijc->fkc", B(u), B(v), np.stack([nets[i] for i in f]))
    return X
