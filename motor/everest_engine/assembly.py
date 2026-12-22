"""Assemblies: two or three parts that touch, held by preloaded bolts. Units: mm, N, MPa.

Parts: each exact body gets its own quadratic tetrahedral mesh; the meshes do not match at the joint.

Contact: points of one face (the slave) against the face in front (the master), with a penalty: a point that enters by d
is pushed back with p = ε·d, a point that leaves carries nothing. Sideways it is held (stick) up to the friction
limit μ·p; from there it slides carrying exactly μ·p. Small sliding: the pairs of points
are found once, on the undeformed shape.

Bolts: a beam between the bearing area under the head and the one under the nut (or the thread in the last part). Each
end follows the mean displacement and rotation of its area and spreads its force on it without stiffening it. Preload in
two steps, as it is done with a wrench: first the bolt pulls with its preload whatever it stretches; then its length is
locked and the loads act, and the bolt takes the part of the load that the stiffness of the joint gives it.
"""
import math

import numpy as np
import scipy.sparse as sp
import scipy.sparse.linalg as spla
from scipy.spatial import cKDTree
from skfem import MeshTet, ElementTetP2, ElementVector, Basis, FacetBasis, Functional, LinearForm, asm
from skfem.quadrature import get_quadrature
from skfem.refdom import RefTri

from . import fea, fastasm, solvers, progress
from .io import write_field
from .trace import span, traced

# metric coarse threads: nominal → (stress area mm², clearance hole ISO 273 medium, bearing diameter under the head)
THREADS = {3: (5.03, 3.4, 5.5), 4: (8.78, 4.5, 7), 5: (14.2, 5.5, 8.5), 6: (20.1, 6.6, 10), 8: (36.6, 9, 13), 10: (58.0, 11, 16),
           12: (84.3, 13.5, 18), 14: (115, 15.5, 21), 16: (157, 17.5, 24), 20: (245, 22, 30), 24: (353, 26, 36)}


# ---------------------------------------------------------------- bolts from the holes

@traced("OpenCascade", "agujeros de las piezas")
def _holes(path):
    """Cylindrical holes of a body: centre, axis, radius and the stretch they cover along the axis."""
    from OCP.BRepAdaptor import BRepAdaptor_Surface
    from OCP.GeomAbs import GeomAbs_Cylinder
    from OCP.TopAbs import TopAbs_REVERSED
    from . import brep
    out = []
    for f in brep.faces(brep.load(path)):
        s = BRepAdaptor_Surface(f)
        if s.GetType() != GeomAbs_Cylinder:
            continue
        c = s.Cylinder()
        ax = c.Axis()
        o = np.array([ax.Location().X(), ax.Location().Y(), ax.Location().Z()])
        d = np.array([ax.Direction().X(), ax.Direction().Y(), ax.Direction().Z()])
        # the surface normal looks away from the axis (unless the frame is left-handed); a hole has the material outside
        inward = (f.Orientation() == TopAbs_REVERSED) == c.Position().Direct()
        if not inward:
            continue
        turn = s.LastUParameter() - s.FirstUParameter()
        a, b = s.FirstVParameter(), s.LastVParameter()
        k = int(np.argmax(np.abs(d)))
        if d[k] < 0:
            d, a, b = -d, -b, -a
        for h in out:  # two half cylinders are one hole
            if abs(h["r"] - c.Radius()) < 1e-3 and abs(h["d"] @ d) > 0.99999 and np.linalg.norm(np.cross(o - h["o"], d)) < 1e-3:
                off = (o - h["o"]) @ d
                if a + off <= h["b"] + 1e-3 and b + off >= h["a"] - 1e-3:
                    h["a"], h["b"], h["turn"] = min(h["a"], a + off), max(h["b"], b + off), h["turn"] + turn
                    break
        else:
            out.append({"o": o, "d": d, "r": c.Radius(), "a": a, "b": b, "turn": turn})
    return [h for h in out if h["turn"] > 1.9 * math.pi]


def _bolts(paths, args):
    """Holes that line up through two or more parts are bolts."""
    holes = [[dict(h, part=i) for h in _holes(p)] for i, p in enumerate(paths)]
    used, bolts = set(), []
    flat = [h for hs in holes for h in hs]
    threaded = args.get("threaded", False)
    for i, h in enumerate(flat):
        if i in used:
            continue
        line = [i]
        for j in range(i + 1, len(flat)):
            g = flat[j]
            if j not in used and abs(g["d"] @ h["d"]) > 0.9999 and np.linalg.norm(np.cross(g["o"] - h["o"], h["d"])) < 0.25:
                line.append(j)
        parts = {flat[j]["part"] for j in line}
        if len(parts) < 2:
            continue
        used.update(line)
        axis = h["d"]
        seg = []
        for j in line:
            g = flat[j]
            off = (g["o"] - h["o"]) @ axis
            seg.append((g["a"] + off, g["b"] + off, g["r"], g["part"]))
        # in each part, the narrowest hole of the line is the bolt's (a wider one on the same axis is a counterbore)
        by = {}
        for s in seg:
            if s[3] not in by or s[2] < by[s[3]][2] - 1e-3:
                by[s[3]] = s
        seg = sorted(by.values(), key=lambda s: s[0])
        clear = min(s[2] for s in seg if not (threaded and s[3] == max(by)))
        d = float(args.get("d") or 0)
        if d <= 0:
            fit = [m for m, t in THREADS.items() if t[1] <= 2 * clear + 0.15]
            if not fit:
                continue
            d = max(fit)
        if d > 2 * clear + 0.05 or 2 * clear > 1.35 * d + 0.3:
            continue  # another hole on a common axis (a bore, a seat), not one for this thread
        # the thread is in the last part; without thread there is a nut at the other end
        flip = threaded and seg[0][3] == max(by)
        if flip:
            seg = [(-b, -a, r, p) for a, b, r, p in reversed(seg)]
            axis = -axis
        bolts.append({"o": h["o"], "axis": axis, "seg": seg, "d": d})
    # one large hole among several small ones is the bore, not a bolt
    count = {}
    for b in bolts:
        count[b["d"]] = count.get(b["d"], 0) + 1
    if count:
        usual = max(count, key=lambda d: (count[d], -d))
        bolts = [b for b in bolts if count[b["d"]] > 1 or count[usual] == 1 or b["d"] <= 1.6 * usual]
    bolts.sort(key=lambda b: (round(b["o"][0], 2), round(b["o"][1], 2), round(b["o"][2], 2)))
    return bolts


def _thread(d):
    if d in THREADS:
        return THREADS[d]
    k = min(THREADS, key=lambda m: abs(m - d))
    a, c, w = THREADS[k]
    return a * (d / k) ** 2, c * d / k, w * d / k


# ---------------------------------------------------------------- meshes and shape functions

class Joined:
    """The parts as one mesh of separate pieces."""

    def __init__(self, meshes):
        self.np = [m.p.shape[1] for m in meshes]
        self.nt = [m.t.shape[1] for m in meshes]
        off = np.cumsum([0] + self.np)
        self.mesh = MeshTet(np.hstack([m.p for m in meshes]), np.hstack([m.t + o for m, o in zip(meshes, off)]))
        self.elem = ElementVector(ElementTetP2())
        self.basis = Basis(self.mesh, self.elem, intorder=2)
        # MeshTet may sort the vertices of an element, never the elements nor the points
        self.part_t = np.repeat(np.arange(len(meshes)), self.nt)
        self.part_p = np.repeat(np.arange(len(meshes)), self.np)
        m = self.mesh
        self.bf = m.boundary_facets()
        self.owner = m.f2t[0, self.bf]
        v = m.p[:, m.facets[:, self.bf]]  # (3, 3, nf)
        self.tri = v.transpose(2, 1, 0)
        n = np.cross(self.tri[:, 1] - self.tri[:, 0], self.tri[:, 2] - self.tri[:, 0])
        out = self.tri.mean(axis=1) - m.p[:, m.t[:, self.owner]].mean(axis=1).T
        n[(n * out).sum(1) < 0] *= -1
        self.area = np.linalg.norm(n, axis=1) / 2
        self.normal = n / np.maximum(np.linalg.norm(n, axis=1), 1e-30)[:, None]
        self.centre = self.tri.mean(axis=1)
        self.part_f = self.part_t[self.owner]
        # inverse map of every element: reference coordinates of a point
        p0 = m.p[:, m.t[0]].T
        J = np.stack([m.p[:, m.t[k]].T - p0 for k in (1, 2, 3)], axis=2)
        self._p0, self._Ji = p0, np.linalg.inv(J)

    def rows(self, el, x):
        """Displacement at points x (n, 3) of elements el as three sparse matrices (n, ndof), one per component."""
        X = np.einsum("nij,nj->ni", self._Ji[el], x - self._p0[el]).T
        se = self.elem.elem
        nb = 10
        phi = np.stack([se.lbasis(X, a)[0] * np.ones(X.shape[1]) for a in range(nb)], axis=1)
        dofs = self.basis.element_dofs[:, el].T
        n = len(el)
        r = np.repeat(np.arange(n), nb)
        return [sp.csr_matrix((phi.ravel(), (r, dofs[:, k::3].ravel())), shape=(n, self.basis.N)) for k in range(3)]

    def points(self, facets, order=4):
        """Quadrature points on boundary facets: positions, weights (mm²), the facet and its barycentric coordinates."""
        X, W = get_quadrature(RefTri, order)
        bary = np.stack([1 - X[0] - X[1], X[0], X[1]])  # (3, nq)
        nq = X.shape[1]
        x = np.einsum("fvc,vq->fqc", self.tri[facets], bary).reshape(-1, 3)
        w = (2 * self.area[facets][:, None] * W[None, :]).ravel()
        return x, w, np.repeat(facets, nq), np.tile(bary.T, (len(facets), 1))


# ---------------------------------------------------------------- contact

class Contact:
    """All the pairs of points in contact, or that can come into contact, between different parts."""

    def __init__(self, J, detect, close, eps_of, kind, mu):
        self.J, self.kind, self.mu = J, kind, mu
        n = max(J.part_f) + 1
        X, W, Q, N, SF, SB, MF, MB, G0 = [], [], [], [], [], [], [], [], []
        self.pairs = []
        for a in range(n):
            for b in range(a + 1, n):
                fa, fb = self._facing(a, b, detect), self._facing(b, a, detect)
                if len(fa) == 0 or len(fb) == 0:
                    continue
                # the finer side gives the points
                s, m = (fa, fb) if J.area[fa].mean() <= J.area[fb].mean() else (fb, fa)
                x, w, sf, sb = J.points(s)
                q, mf, mb, g = self._project(x, J.normal[sf], m, detect)
                ok = mf >= 0
                if not ok.any():
                    continue
                self.pairs.append((a, b, float(w[ok].sum())))
                X.append(x[ok]); W.append(w[ok]); Q.append(q[ok]); N.append(J.normal[mf[ok]]); SF.append(sf[ok]); SB.append(sb[ok]); MF.append(mf[ok]); MB.append(mb[ok]); G0.append(g[ok])
        if not X:
            raise ValueError(f"Las piezas no se tocan: no hay caras enfrentadas a menos de {detect:g} mm")
        self.x, self.w, self.q, self.n = np.vstack(X), np.hstack(W), np.vstack(Q), np.vstack(N)
        self.sf, self.sb, self.mf, self.mb = np.hstack(SF), np.vstack(SB), np.hstack(MF), np.vstack(MB)
        g0 = np.hstack(G0)
        if (g0 < -max(close, 0.05)).any():
            raise ValueError(f"Las piezas se solapan {-g0.min():.2f} mm: colócalas de forma que las caras se toquen")
        self.g0 = np.where(np.abs(g0) <= close, 0.0, g0)
        self.eps = eps_of(self.sf, self.mf)
        # sideways, softer: a point that holds moves under a tenth of a micron before it slides, and the turns are fewer
        self.et = self.eps * (0.05 if kind == "rozamiento" else 1.0)
        S, M = J.rows(J.owner[self.sf], self.x), J.rows(J.owner[self.mf], self.q)
        R = [s - m for s, m in zip(S, M)]
        t1 = np.cross(self.n, np.where(np.abs(self.n[:, :1]) < 0.9, [[1.0, 0, 0]], [[0, 1.0, 0]]))
        t1 /= np.linalg.norm(t1, axis=1)[:, None]
        t2 = np.cross(self.n, t1)
        pick = lambda d: sum(sp.diags(d[:, k]) @ R[k] for k in range(3)).tocsr()
        self.t1, self.t2 = t1, t2
        self.Gn, self.G1, self.G2 = pick(self.n), pick(t1), pick(t2)
        self.on = self.g0 <= 0
        self.slides = None
        self.hist = None  # (traction at the end of the preload, sliding then)

    def _facing(self, a, b, detect):
        """Facets of a with a facet of b in front, within reach."""
        J = self.J
        ia, ib = np.nonzero(J.part_f == a)[0], np.nonzero(J.part_f == b)[0]
        x, w, f, _ = J.points(ia, 2)
        _, mf, _, _ = self._project(x, J.normal[f], ib, detect)
        return np.unique(f[mf >= 0])

    def _project(self, x, nx, facets, detect):
        """For each point, the place in front of it on these facets: (q, facet or −1, barycentric, signed gap)."""
        J = self.J
        tri, nf = J.tri[facets], J.normal[facets]
        rad = np.linalg.norm(tri - J.centre[facets][:, None], axis=2).max()
        tree = cKDTree(J.centre[facets])
        k = min(40, len(facets))
        dist, idx = tree.query(x, k=k, distance_upper_bound=rad + detect)
        if k == 1:
            dist, idx = dist[:, None], idx[:, None]
        r, c = np.nonzero(np.isfinite(dist))
        f = idx[r, c]
        facing = (nx[r] * nf[f]).sum(1) < -0.6
        r, f = r[facing], f[facing]
        out_q, out_f, out_g = np.zeros_like(x), np.full(len(x), -1), np.zeros(len(x))
        out_b = np.zeros((len(x), 3))
        if len(r) == 0:
            return out_q, out_f, out_b, out_g
        q = fea._closest_on_triangles(x[r], tri[f, 0], tri[f, 1], tri[f, 2])
        v = x[r] - q
        g = (v * nf[f]).sum(1)
        side = np.linalg.norm(v - g[:, None] * nf[f], axis=1)
        ok = (np.abs(g) <= detect) & (side <= 1e-3 + 0.02 * rad)
        r, f, q, g = r[ok], f[ok], q[ok], g[ok]
        o = np.lexsort((np.abs(g), r))
        r, f, q, g = r[o], f[o], q[o], g[o]
        first = np.unique(r, return_index=True)[1]
        r, f, q, g = r[first], f[first], q[first], g[first]
        a, b, c = tri[f, 0], tri[f, 1], tri[f, 2]
        n = np.cross(b - a, c - a); nn = (n * n).sum(1)
        l1 = (np.cross(c - b, q - b) * n).sum(1) / nn
        l2 = (np.cross(a - c, q - c) * n).sum(1) / nn
        out_q[r], out_f[r], out_g[r] = q, facets[f], g
        out_b[r] = np.stack([l1, l2, 1 - l1 - l2], axis=1)
        return out_q, out_f, out_b, out_g

    # state of the points for a displacement
    def gap(self, u):
        return self.g0 + self.Gn @ u

    def pressure(self, u):
        g = self.gap(u)
        return -self.eps * g if self.kind == "pegado" else np.where(g < 0, -self.eps * g, 0.0)

    def _slip(self, u):
        return np.stack([self.G1 @ u, self.G2 @ u], axis=1)

    def _trial(self, d):
        """Traction if the point held: what it carried at the end of the preload plus the stiffness times what it moved."""
        t0, d0 = self.hist if self.hist is not None else (0.0, 0.0)
        return t0 + self.et[:, None] * (d - d0)

    def traction(self, u):
        if self.kind == "sin":
            return np.zeros((len(self.w), 2))
        t = self._trial(self._slip(u))
        if self.kind == "pegado":
            return t
        lim, size = self.mu * self.pressure(u), np.linalg.norm(t, axis=1)
        return t * np.minimum(1.0, lim / np.maximum(size, 1e-30))[:, None]

    def system(self):
        """Stiffness and right-hand side of the contact, linearised at the last displacement. A point that holds is a
        spring; one that slides carries μ·p along its slip and is stiff only across it. How the friction
        follows the pressure is left one turn behind: the matrix stays symmetric and positive definite, and the number of
        turns turns out the same as with the full (not symmetric) tangent."""
        glued = self.kind == "pegado"
        kn = self.w * self.eps * (1.0 if glued else self.on)
        K = self.Gn.T @ sp.diags(kn) @ self.Gn
        f = -(self.Gn.T @ (kn * self.g0))
        if self.kind == "sin":
            return K, f
        t0, d0 = self.hist if self.hist is not None else (np.zeros((len(kn), 2)), np.zeros((len(kn), 2)))
        on = np.ones(len(kn)) if glued else self.on.astype(float)
        a = c = self.et.copy()
        a, c, b = a.copy(), c.copy(), np.zeros(len(a))
        r = t0 - self.et[:, None] * d0  # t = r + k·d
        if self.slides is not None and self.slides.any():
            q = self.slides
            m, dk, lim, size = self.dir[q], self.dk[q], self.lim[q], self.size[q]
            across = self.et[q] * lim / size
            along = 1e-7 * self.eps[q]
            a[q] = across * (1 - m[:, 0] ** 2) + along
            c[q] = across * (1 - m[:, 1] ** 2) + along
            b[q] = -across * m[:, 0] * m[:, 1]
            r[q] = lim[:, None] * m - np.stack([a[q] * dk[:, 0] + b[q] * dk[:, 1], b[q] * dk[:, 0] + c[q] * dk[:, 1]], axis=1)
        w = self.w * on
        K = K + self.G1.T @ sp.diags(w * a) @ self.G1 + self.G2.T @ sp.diags(w * c) @ self.G2
        if b.any():
            X = self.G1.T @ sp.diags(w * b) @ self.G2
            K = K + X + X.T
        return K, f - self.G1.T @ (w * r[:, 0]) - self.G2.T @ (w * r[:, 1])

    def force(self, u):
        """What the contact does to the parts at this displacement (as it adds to K·u)."""
        t = self.traction(u)
        return -(self.Gn.T @ (self.w * self.pressure(u))) + self.G1.T @ (self.w * t[:, 0]) + self.G2.T @ (self.w * t[:, 1])

    def update(self, u):
        """Which points touch and which slide at this displacement."""
        if self.kind == "pegado":
            return
        self.on = self.gap(u) < 0
        if self.kind == "rozamiento":
            self.dk = self._slip(u)
            t = self._trial(self.dk)
            self.size = np.maximum(np.linalg.norm(t, axis=1), 1e-30)
            self.lim = self.mu * self.pressure(u)
            self.slides = self.on & (self.size > self.lim)
            self.dir = t / self.size[:, None]

    def lock(self, u):
        """End of the preload: what the friction carries and where each point is, to go on from there."""
        self.hist = (self.traction(u), self._slip(u))
        self.slides = None


# ---------------------------------------------------------------- bolts

class NoSeat(ValueError):
    """A line of holes with nowhere to rest a head or a nut."""


class Bolt:
    def __init__(self, J, b, args):
        self.J = J
        d, self.d = b["d"], b["d"]
        self.As, _, dw = _thread(d)
        self.dw = float(args.get("dw") or 0) or dw
        self.axis = b["axis"]
        o, seg = b["o"], b["seg"]
        s0, s1 = seg[0][0], seg[-1][1]
        self.head = o + s0 * self.axis
        wa, xa, Ra = self._bearing(self.head, -self.axis, seg[0])
        self.threaded = bool(args.get("threaded", False))
        if self.threaded:
            depth = min(1.0 * d, 0.9 * (seg[-1][1] - seg[-1][0]))
            wb, xb, Rb = self._thread_area(o, seg[-1], depth)
            self.end = o + (seg[-1][0] + depth / 2) * self.axis
            extra = 0.4 * d
        else:
            self.end = o + s1 * self.axis
            wb, xb, Rb = self._bearing(self.end, self.axis, seg[-1])
            extra = 0.8 * d
        self.L = float((self.end - self.head) @ self.axis)
        self.A, self.B = self._follow(wa, xa, Ra, self.head), self._follow(wb, xb, Rb, self.end)
        E = float(args.get("E") or 205_000.0)
        G = E / 2.6
        d3 = math.sqrt(4 * self.As / math.pi)
        self.d3 = d3
        I = math.pi * d3 ** 4 / 64
        self.k = E * self.As / (self.L + extra)
        a = self.axis
        e1 = np.cross(a, [1, 0, 0]) if abs(a[0]) < 0.9 else np.cross(a, [0, 1, 0])
        e1 /= np.linalg.norm(e1)
        e2 = np.cross(a, e1)
        T = np.vstack([e1, e2, a])
        # beam without its axial part: bending and shear in both planes (Timoshenko), and a little torsion
        L = self.L
        kb = np.zeros((12, 12))
        phi = 12 * E * I / (G * 0.9 * self.As * L * L)
        c = E * I / (L ** 3 * (1 + phi))
        def plane(iu, it, sg):
            q = [iu, it, iu + 6, it + 6]
            m = c * np.array([[12, sg * 6 * L, -12, sg * 6 * L], [sg * 6 * L, (4 + phi) * L * L, -sg * 6 * L, (2 - phi) * L * L],
                              [-12, -sg * 6 * L, 12, -sg * 6 * L], [sg * 6 * L, (2 - phi) * L * L, -sg * 6 * L, (4 + phi) * L * L]])
            kb[np.ix_(q, q)] += m
        plane(0, 4, 1)    # moves along e1, turns about e2
        plane(1, 3, -1)   # moves along e2, turns about e1
        kt = G * 2 * I / L
        kb[np.ix_([5, 11], [5, 11])] += kt * np.array([[1, -1], [-1, 1]])
        self.kb = kb
        self.T = np.kron(np.eye(4), T)
        self.C = sp.vstack([self.A, self.B]).tocsr()             # 12 numbers from the displacement of the parts
        self.cl = sp.csr_matrix(self.T) @ self.C                 # … in the axes of the bolt
        self.stretch = (self.cl[8] - self.cl[2]).tocsr()         # how much the two ends move apart
        self.K_side = (self.cl.T @ sp.csr_matrix(kb) @ self.cl).tocsr()
        self.K_axial = (self.stretch.T @ self.stretch * self.k).tocsr()
        self.e0 = 0.0
        self.preload = 0.0

    def _bearing(self, at, outward, seg):
        """Area under the head (or the nut): the ring of the outer face around the hole."""
        J = self.J
        r = seg[2]
        v = J.centre - at
        s = v @ outward
        rho = np.linalg.norm(v - s[:, None] * outward, axis=1)
        on = (J.part_f == seg[3]) & (np.abs(s) < 0.05) & (J.normal @ outward > 0.98)
        f = np.nonzero(on & (rho < self.dw / 2) & (rho > 0.8 * r))[0]
        if len(f) < 6:  # coarse mesh for this head: the facets that touch the hole
            f = np.nonzero(on & (rho < max(self.dw, 2.6 * r) * 0.75))[0]
        if len(f) < 3:
            raise NoSeat(f"El tornillo M{self.d:g} no tiene cara plana donde apoyar la cabeza o la tuerca (agujero de {2 * r:.1f} mm)")
        x, w, ff, _ = J.points(f)
        return w, x, J.rows(J.owner[ff], x)

    def _thread_area(self, o, seg, depth):
        J = self.J
        v = J.centre - o
        s = v @ self.axis
        rad = v - s[:, None] * self.axis
        rho = np.linalg.norm(rad, axis=1)
        on = (J.part_f == seg[3]) & (np.abs(rho - seg[2]) < 0.15 * seg[2]) & ((J.normal * rad).sum(1) < -0.7 * rho) & (s > seg[0] - 1e-3) & (s < seg[0] + depth)
        f = np.nonzero(on)[0]
        if len(f) < 6:
            raise NoSeat("El agujero roscado no tiene malla suficiente: reduce el tamaño de elemento")
        x, w, ff, _ = J.points(f)
        return w, x, J.rows(J.owner[ff], x)

    @staticmethod
    def _follow(w, x, R, centre):
        """Mean displacement and mean rotation of an area, as six rows on the displacement of the parts."""
        w = w / w.sum()
        r = x - centre
        m = sp.csr_matrix(w) 
        t = [m @ R[k] for k in range(3)]
        c = w @ r
        r = r - c
        I = (w[:, None, None] * ((r * r).sum(1)[:, None, None] * np.eye(3) - r[:, :, None] * r[:, None, :])).sum(0)
        Ii = np.linalg.inv(I)
        W = lambda k: sp.csr_matrix(w * r[:, k])
        turn = [W(1) @ R[2] - W(2) @ R[1], W(2) @ R[0] - W(0) @ R[2], W(0) @ R[1] - W(1) @ R[0]]
        th = [sum(Ii[i, k] * turn[k] for k in range(3)) for i in range(3)]
        # displacement of the centre itself: mean displacement minus what the rotation adds at the mean point
        t = [t[0] - (th[1] * c[2] - th[2] * c[1]), t[1] - (th[2] * c[0] - th[0] * c[2]), t[2] - (th[0] * c[1] - th[1] * c[0])]
        return sp.vstack(t + th).tocsr()

    def forces(self, u):
        q = np.asarray(self.cl @ u).ravel()
        r = self.kb @ q
        N = self.k * (float((self.stretch @ u)[0]) - self.e0)
        V = math.hypot(r[6], r[7])
        M = max(math.hypot(r[3], r[4]), math.hypot(r[9], r[10]))
        sig, bend, tau = N / self.As, 32 * M / (math.pi * self.d3 ** 3), V / self.As
        return {"axial_n": N, "shear_n": V, "bending_nmm": M, "axial_mpa": sig, "bending_mpa": bend, "von_mises_mpa": math.sqrt((abs(sig) + bend) ** 2 + 3 * tau ** 2)}

    def shape(self, u):
        """Head, shank and nut as triangles that move with the bolt's ends, for the viewer."""
        qa, qb = np.asarray(self.A @ u).ravel(), np.asarray(self.B @ u).ravel()
        a = self.axis
        e1 = self.T[0, :3]; e2 = self.T[1, :3]
        d, L = self.d, self.L
        tail = L + (0.5 * d if self.threaded else 1.0 * d)
        rings = [(-0.65 * d, 0.0, 6), (-0.65 * d, 0.85 * d, 6), (-1e-3, 0.85 * d, 6), (-1e-3, d / 2, 24), (tail, d / 2, 24), (tail, 0.0, 24)]
        P, T = [], []
        def lathe(rs, n):
            base = sum(len(x) for x in P)
            th = np.arange(n) * 2 * math.pi / n
            for s, r in rs:
                P.append(self.head + s * a + r * (np.cos(th)[:, None] * e1 + np.sin(th)[:, None] * e2))
            for k in range(len(rs) - 1):
                for i in range(n):
                    j = (i + 1) % n
                    p, q, r, s = base + k * n + i, base + k * n + j, base + (k + 1) * n + i, base + (k + 1) * n + j
                    T.append((p, s, q)); T.append((p, r, s))
        lathe([(-0.65 * d, 1e-4), (-0.65 * d, 0.85 * d), (-1e-3, 0.85 * d), (-1e-3, 1e-4)], 6)
        lathe([(-1e-3, 1e-4), (-1e-3, d / 2), (tail, d / 2), (tail, 1e-4)], 20)
        if not self.threaded:
            lathe([(L + 1e-3, 1e-4), (L + 1e-3, 0.85 * d), (L + 0.8 * d, 0.85 * d), (L + 0.8 * d, 1e-4)], 6)
        P = np.vstack(P)
        s = np.clip((P - self.head) @ a / L, 0, 1)[:, None]
        U = (1 - s) * (qa[:3] + np.cross(qa[3:], P - self.head)) + s * (qb[:3] + np.cross(qb[3:], P - self.end))
        return P, np.array(T, dtype=np.int64), U


# ---------------------------------------------------------------- the analysis

def solve(args):
    parts = args["parts"]
    h = [float(p["h"]) for p in parts]
    progress.report("Mallando las piezas", 0.02)
    meshes = [fea.mesh_brep(p["brep"], p["h"], 8) for p in parts]
    J = Joined(meshes)
    basis, mesh = J.basis, J.mesh
    n = basis.N
    limit = int(args.get("max_dofs", 300_000))
    if n > limit:
        raise ValueError(f"Malla demasiado fina para el contacto ({n:,} grados de libertad, máximo {limit:,}): aumenta el tamaño de elemento".replace(",", "."))
    E = np.array([p["E"] for p in parts])[J.part_t]
    nu = np.array([p["nu"] for p in parts])[J.part_t]
    lam, mu = E * nu / ((1 + nu) * (1 - 2 * nu)), E / (2 * (1 + nu))
    K = fastasm.stiffness(basis, lam, mu)
    tol = max(0.02, 0.05 * min(h))
    fixed = fea.facets_on(mesh, args["fixed"], tol, J.normal)
    if len(fixed) == 0:
        raise ValueError("Ninguna cara de la malla coincide con la fijación")
    D = basis.get_dofs(facets=fixed).all()
    f = np.zeros(n)
    for load in args.get("loads", []):
        lf = fea.facets_on(mesh, load["tris"], tol, J.normal)
        if len(lf) == 0:
            raise ValueError("Ninguna cara de la malla coincide con la carga")
        fb = FacetBasis(mesh, basis.elem, facets=lf)
        area = Functional(lambda w: 1.0 + 0 * w.x[0]).assemble(fb)
        tr = np.array(load.get("force", [0, 0, 0]), dtype=float) / area
        p = float(load.get("pressure", 0.0))
        f += asm(LinearForm(lambda v, w: (tr[0] - p * w.n[0]) * v[0] + (tr[1] - p * w.n[1]) * v[1] + (tr[2] - p * w.n[2]) * v[2]), fb)

    progress.report("Buscando el contacto", 0.1)
    size = np.sqrt(4 * J.area / math.sqrt(3))
    Ep = np.array([p["E"] for p in parts])
    factor = float(args.get("penalty", 30))
    eps_of = lambda sf, mf: factor * np.minimum(Ep[J.part_f[sf]], Ep[J.part_f[mf]]) / np.maximum(size[sf], size[mf])
    with span("EVEREST (conjuntos)", "parejas de contacto"):
        con = Contact(J, float(args.get("detect", 0.3)), float(args.get("close", 0.05)), eps_of, args.get("contact", "rozamiento"), float(args.get("mu", 0.15)))
    b_args = args.get("bolts") or {}
    with span("EVEREST (conjuntos)", "tornillos"):
        bolts, why = [], None
        for b in _bolts([p["brep"] for p in parts], b_args) if b_args.get("on", True) else []:
            try:
                bolts.append(Bolt(J, b, b_args))
            except NoSeat as e:
                why = why or e
        if why and not bolts:
            raise why
    # every part must be held by something: the fixed faces, or a joint that leads to them
    held = set(J.part_t[mesh.f2t[0, fixed]])
    links = [(a, b) for a, b, _ in con.pairs]
    for _ in parts:
        for a, b in links:
            if a in held or b in held:
                held |= {a, b}
    if len(held) < len(parts):
        raise ValueError(f"La pieza {min(set(range(len(parts))) - held) + 1} no toca a ninguna que esté sujeta")

    free = np.setdiff1d(np.arange(n), D)
    # a whisper of stiffness everywhere: a part that friction alone holds does not make the matrix singular before it touches
    K = (K + sp.diags(np.full(n, 1e-10 * K.diagonal().mean()))).tocsr()
    cut = lambda M: M.tocsc()[:, free].tocsr()
    whole = (con.Gn, con.G1, con.G2)
    con.Gn, con.G1, con.G2 = (cut(M) for M in whole)
    pull = [np.asarray(cut(b.stretch).todense()).ravel() for b in bolts]
    base = cut(K)[free]
    for b in bolts:
        base = base + cut(b.K_side)[free]
    lin = _Solver(len(free))
    size_all = float(np.ptp(mesh.p, axis=1).max())
    total = {"it": 0}
    loose = "Una pieza se suelta: ni el contacto, ni el rozamiento, ni los tornillos la sujetan frente a la carga"

    def newton(A, rhs, u, scale, what, lo, hi, turns=40):
        """Contact and friction to convergence: until the parts, the bolts and the contact balance at every node."""
        fresh = not u.any()
        if not fresh:
            con.update(u)  # (from rest, the faces that touch start as touching)
        Au = A @ u
        res = float(np.linalg.norm(Au + con.force(u) - rhs) / scale)
        past = [res]
        for it in range(turns):
            Kc, fc = con.system()
            un = lin.solve(A + Kc, rhs + fc)
            total["it"] += 1
            if not np.isfinite(un).all() or np.abs(un).max() > 0.5 * size_all:
                return u, 1.0, True
            d = un - u
            Ad = A @ d
            # a whole step when it brings the balance closer; a part of it when contact would jump back and forth
            best = None
            for a in (1.0, 0.5, 0.25, 0.1):
                v = u + a * d
                q = float(np.linalg.norm(Au + a * Ad + con.force(v) - rhs) / scale)
                if best is None or q < best[0]:
                    best = (q, a)
                if q <= max(past[-4:]) or q < 3e-4 or (fresh and it == 0):
                    break
            res, a = best
            past.append(res)
            if fresh and it == 0:
                past = [res]
            u, Au = u + a * d, Au + a * Ad
            con.update(u)
            progress.report(f"{what}: vuelta {it + 1}, desequilibrio {100 * res:.2g} %", lo + (hi - lo) * min(1, (it + 1) / 15), step=a)
            if res < 3e-4:
                break
        return u, res, False

    # 1. preload: the bolts pull with their force, whatever they stretch
    u = np.zeros(len(free))
    preload = float(b_args.get("preload") or 0)
    kind = con.kind
    if bolts:
        if kind == "rozamiento":
            con.kind = "sin"  # while the wrench turns, the faces settle against each other
        # the faces press under each bolt and gape beyond a cone from its head: a start close to the end saves turns
        near = np.zeros(len(con.w), bool)
        for b in bolts:
            v = con.x - b.head
            s = v @ b.axis
            rho = np.linalg.norm(v - s[:, None] * b.axis, axis=1)
            near |= (s > -0.5) & (s < b.L + 0.5) & (rho < b.dw / 2 + 0.6 * np.minimum(s, np.maximum(b.L - s, 0)))
        if near.any():
            con.on = near & (con.g0 <= 0)
        rhs = np.zeros(len(free))
        for b, c in zip(bolts, pull):
            b.preload = preload if preload > 0 else 0.7 * float(b_args.get("yield", 640)) * b.As
            rhs -= b.preload * c
        size = float(np.linalg.norm(rhs))
        u, err, off = newton(base, rhs, u, size, "Apretando los tornillos", 0.5, 0.65)
        if off or err > 0.01:
            raise ValueError("Los tornillos no llegan a cerrar la junta: comprueba que las piezas se tocan alrededor de cada tornillo")
        A, fixed_part = base, np.zeros(len(free))
        for b, c in zip(bolts, pull):
            b.e0 = float(c @ u) - b.preload / b.k
            A = A + cut(b.K_axial)[free]
            fixed_part += b.k * b.e0 * c
        p1 = con.pressure(u)
        con.kind = kind
        con.lock(u)
    else:
        A, fixed_part, p1, size = base, np.zeros(len(free)), None, 0.0
    g = f[free]
    # 2. the loads, with the bolts at their length; in portions if the joint does not take them at once
    size = max(size, float(np.linalg.norm(g)), 1e-12)
    u0, t, dt, tries = u, 0.0, 1.0, 0
    while t < 1:
        q = min(1.0, t + dt)
        if not u0.any():
            con.on, con.slides = con.g0 <= 0, None
        v, err, off = newton(A, q * g + fixed_part, u0, size, "Aplicando la carga" + (f" ({100 * q:.0f} %)" if q < 1 or t > 0 else ""), 0.65 + 0.27 * t, 0.65 + 0.27 * q, 30 if dt > 0.2 else 40)
        if not off and err < (3e-4 if dt > 0.2 else 0.003):
            u0, t = v, q
            continue
        tries += 1
        dt = 0.25 if dt == 1 else dt / 2
        if tries > 3:
            at = "" if t == 0 else f" (aguanta hasta un {100 * t:.0f} % de la carga)"
            raise ValueError((loose if off else "La unión no aguanta: desliza o se abre del todo sin encontrar equilibrio") + at + ". Prueba con más precarga, más rozamiento o más tornillos")
    con.Gn, con.G1, con.G2 = whole
    u = np.zeros(n)
    u[free] = u0

    progress.report("Tensiones", 0.94)
    react = K @ u
    p = con.pressure(u)
    t = con.traction(u)
    nodal, vm_max, energy, gauss = fea._von_mises(basis, u, lam[:, None], mu[:, None])
    U = fea._vertex_vectors(basis, u)
    umag = np.linalg.norm(U, axis=1)
    pc, gap = _to_nodes(J, con, p), _to_nodes(J, con, np.maximum(con.gap(u), 0))
    fields = {"von_mises": nodal, "energia_deformacion": energy, "desplazamiento": umag, "u": U, "presion_contacto": pc, "apertura": gap,
              "pieza": J.part_p.astype(float) + 1}
    import meshio
    with span("meshio", "escribir resultados"):
        meshio.write(args["vtu"], meshio.Mesh(mesh.p.T, fea._cells(mesh), point_data=fields))
        pts, tris = [mesh.p.T], [fea._surface(mesh)]
        extra = {k: [v] for k, v in fields.items()}
        off = mesh.p.shape[1]
        rb = [b.forces(u) for b in bolts]
        for b, r in zip(bolts, rb):
            P, T, Ub = b.shape(u)
            pts.append(P); tris.append(T + off); off += len(P)
            for k in extra:
                extra[k].append(Ub if k == "u" else np.full(len(P), r["von_mises_mpa"] if k == "von_mises" else 0.0) if k != "desplazamiento" else np.linalg.norm(Ub, axis=1))
        write_field(args["field"], np.vstack(pts), np.vstack(tris), {k: (np.vstack(v) if k == "u" else np.hstack(v)) for k, v in extra.items()})

    # balance: what the fixed faces give back against what was applied
    comp = basis.split_indices()
    applied = np.array([f[i].sum() for i in comp])
    # contact and bolts are internal: the sum of K·u over the held dofs is the reaction, up to them touching those dofs
    inner = np.zeros(n)
    for b in bolts:
        q = b.stretch.T @ np.array([b.k * (float((b.stretch @ u)[0]) - b.e0)])
        inner += np.asarray(q).ravel() + b.K_side @ u
    inner += con.force(u)
    R = react + inner - f
    reacted = np.array([R[np.intersect1d(i, D)].sum() for i in comp])
    scale = max(np.linalg.norm(applied), 1e-9)
    touch1 = con.w[p1 > 0].sum() if p1 is not None else con.w[con.g0 <= 0].sum()
    open_area = con.w[((p1 > 0) if p1 is not None else (con.g0 <= 0)) & (p <= 0)].sum()
    normal = float(con.w @ p)
    shear = np.linalg.norm((con.w[:, None] * (t[:, :1] * con.t1 + t[:, 1:] * con.t2)).sum(0)) if len(t) else 0.0
    cap = con.mu * normal if con.kind == "rozamiento" else 0.0
    slide = con.slides if con.kind == "rozamiento" and con.slides is not None else np.zeros(len(p), bool)
    if con.kind == "pegado":
        open_area, touch = 0.0, con.w.sum()
    else:
        touch = con.w[p > 0].sum()
    return {
        "parts": [{"max_von_mises_mpa": float(nodal[J.part_p == i].max()), "elements": int(J.nt[i])} for i in range(len(parts))],
        "max_von_mises_mpa": vm_max, "max_von_mises_gauss_mpa": gauss, "max_displacement_mm": float(umag.max()),
        "elements": int(mesh.t.shape[1]), "dofs": int(n), "iterations": total["it"], "converged": bool(err < 1e-3), "imbalance_pct": 100 * err,
        "contact_area_mm2": float(touch), "opened_pct": float(100 * open_area / max(touch1, 1e-9)),
        "max_contact_mpa": float(pc.max()), "contact_force_n": normal, "max_opening_mm": float(np.maximum(con.gap(u)[con.g0 <= 0], 0).max(initial=0)),
        "friction_force_n": float(shear), "friction_use_pct": float(100 * shear / cap) if cap > 0 else 0.0,
        "sliding_pct": float(100 * con.w[slide].sum() / max(con.w[p > 0].sum(), 1e-9)),
        "applied_force_n": float(np.linalg.norm(applied)), "reaction_error_pct": float(100 * np.linalg.norm(applied + reacted) / scale) if scale > 1e-6 else 0.0,
        "bolts": [{"d": b.d, "at": [float(x) for x in b.head], "preload_n": b.preload, "k_n_mm": b.k, "grip_mm": b.L, "as_mm2": b.As, **r} for b, r in zip(bolts, rb)],
        "pairs": [[a + 1, b + 1, s] for a, b, s in con.pairs],
    }


def _to_nodes(J, con, v):
    """A value of the contact points at the vertices of the two faces."""
    tri = J.mesh.facets[:, J.bf].T
    acc, w = np.zeros(J.mesh.p.shape[1]), np.zeros(J.mesh.p.shape[1])
    for f, b in ((con.sf, con.sb), (con.mf, con.mb)):
        for k in range(3):
            c = np.clip(b[:, k], 0, 1) * con.w
            np.add.at(acc, tri[f, k], c * v); np.add.at(w, tri[f, k], c)
    return acc / np.maximum(w, 1e-30) * (w > 0)


class _Solver:
    """Cholesky of each turn (the pattern changes with the points that touch, so nothing is kept)."""

    def __init__(self, n):
        self.direct = solvers.use_pardiso(n)

    def solve(self, M, r):
        if self.direct:
            return solvers.spd_solve(M.tocsr(), r)
        with span("SciPy · SuperLU", "resolver (directo)"):
            return spla.splu(M.tocsc(), permc_spec="MMD_AT_PLUS_A", diag_pivot_thresh=0.0, options={"SymmetricMode": True}).solve(r)
