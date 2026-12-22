"""From a rough voxel body (a topology optimisation, a lattice, a scan) to a smooth, exact and editable B-rep.

1. The body arrives as a coverage field (0..1 per cell) sampled from the voxels. Where a design space is given, the field
   is continued outside it, so smoothing does not eat the contact with its faces; they come back exact at the end, by
   intersecting with the original B-rep.
2. A light Gaussian smoothing that keeps the volume gives the reference surface, and its signed distance.
3. A closed quadrilateral control mesh over it, cleaned so that few vertices have other than four neighbours.
4. The smoothest Catmull-Clark surface that stays between the reference and the allowance outside it (subd.py).
5. Bicubic patches with continuous curvature, degree 5 around the special vertices to meet in tangency; sewn into a solid.
"""
import json
import os

import numpy as np
from scipy import ndimage as ndi

from scipy.spatial import cKDTree

from . import brep, progress, quads, subd
from .trace import span

NP = "NumPy/SciPy (código EVEREST en Python)"
OCC = "OpenCascade (build123d)"


def _well_composed(val):
    """Flips samples (the ones nearest to zero) until the inside set has no edge-only or corner-only contacts: then the
    surface between inside and outside is a proper closed surface, without pinched edges or vertices."""
    for _ in range(60):
        s = val < 0
        flip = np.zeros_like(s)
        n = 0
        for ax in range(3):
            a, b = [i for i in range(3) if i != ax]

            def cut(arr, da, db):
                sl = [slice(None)] * 3
                sl[a] = slice(da, arr.shape[a] - 1 + da)
                sl[b] = slice(db, arr.shape[b] - 1 + db)
                return tuple(sl)
            c = {(i, j): cut(s, i, j) for i in (0, 1) for j in (0, 1)}
            d1 = s[c[0, 0]] & s[c[1, 1]] & ~s[c[0, 1]] & ~s[c[1, 0]]
            d2 = ~s[c[0, 0]] & ~s[c[1, 1]] & s[c[0, 1]] & s[c[1, 0]]
            for d, outs in ((d1, ((0, 1), (1, 0))), (d2, ((0, 0), (1, 1)))):
                if d.any():
                    n += int(d.sum())
                    pick = val[c[outs[0]]] <= val[c[outs[1]]]
                    flip[c[outs[0]]] |= d & pick
                    flip[c[outs[1]]] |= d & ~pick
        # two opposite corners of a cube alone inside (or alone outside)
        cor = lambda i, j, k: (slice(i, s.shape[0] - 1 + i), slice(j, s.shape[1] - 1 + j), slice(k, s.shape[2] - 1 + k))
        cnt = sum(s[cor(i, j, k)].astype(np.int8) for i in (0, 1) for j in (0, 1) for k in (0, 1))
        for i, j, k in ((0, 0, 0), (0, 0, 1), (0, 1, 0), (0, 1, 1)):
            p, q = cor(i, j, k), cor(1 - i, 1 - j, 1 - k)
            two_in = (cnt == 2) & s[p] & s[q]
            two_out = (cnt == 6) & ~s[p] & ~s[q]
            if two_in.any():
                n += int(two_in.sum())
                r = cor(1 - i, j, k)          # one step towards the other corner, then faces take care of the rest
                flip[r] |= two_in
            if two_out.any():
                n += int(two_out.sum())
                flip[p] |= two_out
        if n == 0:
            return val
        val = np.where(flip & ~s, -1e-3 * np.abs(val).max(), val)
    raise ValueError("La superficie tiene contactos imposibles de resolver a este tamaño de parche: prueba con uno menor")


def _surface_nets(val, origin, q):
    """Closed quadrilateral mesh between inside (val < 0) and outside: V (xyz), Q (n×4, outward)."""
    s = val < 0
    cells = tuple(n - 1 for n in val.shape)
    acc, cnt = np.zeros((*cells, 3)), np.zeros(cells)
    grid = np.indices(val.shape).astype(float)
    quads = []
    for ax in range(3):
        lo = tuple(slice(0, -1) if i == ax else slice(None) for i in range(3))
        hi = tuple(slice(1, None) if i == ax else slice(None) for i in range(3))
        cross = s[lo] != s[hi]
        idx = np.argwhere(cross)
        v0, v1 = val[lo][cross], val[hi][cross]
        t = np.clip(v0 / (v0 - v1), 0.02, 0.98)
        p = idx.astype(float)
        p[:, ax] += t
        a, b = [i for i in range(3) if i != ax]
        ring = []
        for da, db in ((-1, -1), (0, -1), (0, 0), (-1, 0)):
            c = idx.copy()
            c[:, a] += da
            c[:, b] += db
            np.add.at(acc, tuple(c.T), p)
            np.add.at(cnt, tuple(c.T), 1)
            ring.append(np.ravel_multi_index(c.T, cells))
        r = np.stack(ring, 1)
        # (a, b, ax) is right-handed in index order z,y,x for ax = 0 and 2; and x,y,z reverses the handedness
        out = s[lo][cross]
        if ax == 1:
            out = ~out
        r[out] = r[out][:, ::-1]
        quads.append(r)
    Q = np.concatenate(quads)
    used, inv = np.unique(Q, return_inverse=True)
    V = (acc.reshape(-1, 3)[used] / cnt.reshape(-1)[used][:, None])[:, ::-1] * q + origin
    return V, inv.reshape(-1, 4)


class Field:
    """Smooth field with cubic interpolation: value and gradient at points (xyz, mm)."""
    def __init__(self, f, origin, g):
        self.c = ndi.spline_filter(f, order=3, mode="nearest", output=np.float64)
        self.o, self.g = np.asarray(origin, float), g

    def __call__(self, p):
        return ndi.map_coordinates(self.c, ((p - self.o) / self.g).T[::-1], order=3, mode="nearest", prefilter=False)

    def grad(self, p):
        e = 0.35 * self.g
        return np.stack([(self(p + d) - self(p - d)) / (2 * e) for d in np.eye(3) * e], 1)

    def project(self, p, limit, steps=4):
        for _ in range(steps):
            v, d = self(p), self.grad(p)
            m = np.maximum((d * d).sum(1), 1e-12)
            s = -(v / m)[:, None] * d
            ln = np.linalg.norm(s, axis=1)
            p = p + s * np.minimum(1, limit / np.maximum(ln, 1e-12))[:, None]
        return p


def _sew(P):
    from OCP.BRepBuilderAPI import BRepBuilderAPI_Sewing, BRepBuilderAPI_MakeFace
    from OCP.Geom import Geom_BezierSurface
    from OCP.GeomConvert import GeomConvert
    try:
        from OCP.collections import Array2_gp_Pnt as Points  # OpenCascade 8
    except ImportError:
        from OCP.TColgp import TColgp_Array2OfPnt as Points
    from OCP.TopAbs import TopAbs_SHELL
    from OCP.TopExp import TopExp_Explorer
    from OCP.TopoDS import TopoDS
    from OCP.gp import gp_Pnt
    sew = BRepBuilderAPI_Sewing(1e-4)
    for p in P:
        m = len(p)
        arr = Points(1, m, 1, m)
        for i in range(m):
            for j in range(m):
                arr.SetValue(i + 1, j + 1, gp_Pnt(*map(float, p[i, j])))
        s = GeomConvert.SurfaceToBSplineSurface_s(Geom_BezierSurface(arr))
        sew.Add(BRepBuilderAPI_MakeFace(s, 1e-6).Face())
    sew.Perform()
    if sew.NbFreeEdges():
        raise ValueError(f"La superficie no cierra ({sew.NbFreeEdges()} bordes sueltos)")
    shells = []
    ex = TopExp_Explorer(sew.SewedShape(), TopAbs_SHELL)
    while ex.More():
        shells.append(TopoDS.Shell(ex.Current()))
        ex.Next()
    return shells


def _solids(shells):
    """One solid per outer shell; shells inside another one are its cavities."""
    from OCP.BRepBuilderAPI import BRepBuilderAPI_MakeSolid
    from OCP.BRepGProp import BRepGProp
    from OCP.GProp import GProp_GProps
    from OCP.TopoDS import TopoDS_Compound
    from OCP.BRep import BRep_Builder

    def vol(sh):
        g = GProp_GProps()
        BRepGProp.VolumeProperties_s(BRepBuilderAPI_MakeSolid(sh).Solid(), g)
        return g.Mass()
    vs = [(vol(s), s) for s in shells]
    if max(v for v, _ in vs) < 0:       # sewing may keep every face reversed
        vs = [(-v, s.Reversed()) for v, s in vs]
    from OCP.TopoDS import TopoDS
    vs = [(v, TopoDS.Shell(s)) for v, s in vs]
    outer = sorted((x for x in vs if x[0] > 0), key=lambda x: -x[0])
    total = sum(v for v, _ in outer)
    outer = [x for x in outer if x[0] > 0.005 * total]
    inner = [s for v, s in vs if v < 0]
    if len(outer) == 1:
        mk = BRepBuilderAPI_MakeSolid(outer[0][1])
        for s in inner:
            mk.Add(s)
        return mk.Solid(), 1
    if inner:
        raise ValueError("La pieza está partida en varios trozos y alguno tiene huecos cerrados: reduce el suavizado")
    c, b = TopoDS_Compound(), BRep_Builder()
    b.MakeCompound(c)
    for _, s in outer:
        b.Add(c, BRepBuilderAPI_MakeSolid(s).Solid())
    return c, len(outer)


def _reference(rho, weight, full, g, origin, q, sigma, target):
    """Smoothed body: signed distance (mm, negative inside) on the grid and interpolated."""
    f = rho
    if full is not None:
        dist, idx = ndi.distance_transform_edt(~full, return_indices=True)
        f = rho[tuple(idx)]
        f[dist * g > 1.6 * q] = 0
    # the plain filter thins slender members (the volume is kept overall, not locally): give back twice what it takes
    acc, fs = f, ndi.gaussian_filter(f, sigma / g, mode="constant")
    for _ in range(2):
        acc = acc + (f - fs)
        fs = ndi.gaussian_filter(acc, sigma / g, mode="constant")
    gm = np.sqrt(sum(d * d for d in np.gradient(fs))) + 1e-4
    lo, hi = 0.05, 0.95
    for _ in range(30):
        m = (lo + hi) / 2
        big = float((np.clip(0.5 + (fs - m) / gm, 0, 1) * weight).sum()) * g ** 3 > target
        lo, hi = (m, hi) if big else (lo, m)
    ins = fs > lo
    if not ins.any():
        raise ValueError("El suavizado borra la pieza: redúcelo")
    surf = Field(lo - fs, origin, g)
    shell = np.argwhere(ndi.binary_dilation(ins) & ~ndi.binary_erosion(ins))[:, ::-1] * g + origin
    shell = surf.project(shell, 0.5 * g, 6)
    shell = shell[np.abs(surf(shell)) < 5e-3]
    far = ndi.distance_transform_edt(~ins) - ndi.distance_transform_edt(ins)
    near = np.abs(far) < 9
    zz, yy, xx = np.nonzero(near)
    dd = cKDTree(shell).query(np.stack([xx, yy, zz], 1) * g + origin, workers=-1)[0]
    sdf = far * g
    sdf[near] = np.where(ins[near], -dd, dd)
    sdf = np.where(np.abs(far) < 1.6, (lo - fs) / gm * g, sdf).astype(np.float32)
    return Field(sdf, origin, g), sdf


def _cage(field, sdf, g, origin, q, shift=(0.0, 0.0, 0.0)):
    size = np.array(sdf.shape[::-1]) * g
    n = np.ceil(size / q).astype(int) + 2
    o = origin - g / 2 + (size - (n - 1) * q) / 2 + np.array(shift) * q
    zz, yy, xx = np.meshgrid(*[o[k] + q * np.arange(n[k]) for k in (2, 1, 0)], indexing="ij")
    pts = np.stack([xx.ravel(), yy.ravel(), zz.ravel()], 1)
    val = ndi.map_coordinates(sdf, ((pts - origin) / g).T[::-1], order=1, mode="nearest").reshape(xx.shape)
    for ax in range(3):  # closed at the border of the box
        for e in (0, -1):
            sl = [slice(None)] * 3
            sl[ax] = e
            val[tuple(sl)] = np.maximum(val[tuple(sl)], 0.05)
    V, Q = _surface_nets(_well_composed(val), o, q)
    relax = lambda v, f: subd.even_out(v, f, field, q, 8)
    V, Q = quads.clean(relax(V, Q), Q, q, relax, 16)
    return subd.even_out(V, Q, field, q), Q


def _cage_faults(V, Q, field, q):
    """How badly a control mesh follows the surface: faces looking the wrong way or far from it. Where slender members
    fall badly on the grid the mesh is born folded, and no fit can repair that."""
    c = V[Q].mean(1)
    n = subd._unit(np.cross(V[Q[:, 2]] - V[Q[:, 0]], V[Q[:, 3]] - V[Q[:, 1]]))
    look = (n * subd._unit(field.grad(c))).sum(1)
    return float((look < 0.3).sum() + 0.3 * (look < 0.6).sum() + (np.abs(field(c)) > 0.3 * q).sum())


def _best_cage(field, sdf, g, origin, q):
    """The same grid placed in several positions; also a little finer. The one that follows the surface best."""
    best = None
    for scale, shift in ((1, (0, 0, 0)), (1, (.5, .5, .5)), (1, (.5, 0, .25)), (1, (0, .5, .25)), (.93, (0, 0, 0)), (.93, (.5, .5, .5))):
        try:
            V, Q = _cage(field, sdf, g, origin, q * scale, shift)
        except ValueError:
            continue
        f = _cage_faults(V, Q, field, q * scale)
        if best is None or f < best[0]:
            best = (f, V, Q)
        if f == 0:
            break
    if best is None:
        raise ValueError("La superficie tiene contactos imposibles de resolver a este tamaño de parche: prueba con uno menor")
    return best[1], best[2]


def rebuild(a):
    if os.environ.get("EVEREST_REBUILD_DUMP"):
        json.dump(a, open(os.environ["EVEREST_REBUILD_DUMP"], "w"))
    rho = np.clip(np.load(a["field"]).astype(np.float32), 0, 1)
    g, origin, q = a["g"], np.array(a["origin"], float), a["patch"]
    tol, sigma, centred = a["tolerance"], a["smooth"], a.get("centred", False)
    target = float(rho.sum()) * g ** 3
    weight, full, out = np.ones_like(rho), None, None
    if a.get("design_field"):
        weight = np.clip(np.load(a["design_field"]).astype(np.float32), 0, 1)
        full = weight > 0.98
        wi = weight > 0.5
        out = Field((ndi.distance_transform_edt(~wi) - ndi.distance_transform_edt(wi)).astype(np.float32) * g, origin, g)
    outside = (lambda X: out(X)) if out else (lambda X: np.full(len(X), -1e3))
    lo, hi = (-tol / 2, tol / 2) if centred else (0.0, tol)
    pad = min(0.07 * tol + 0.03, 0.25 * tol)

    def band(X):  # strict inside the design space, free a little outside it, where everything is cut away
        r = np.clip(outside(X) / 3, 0, 1)
        return (lo + pad) * (1 - r) - r, (hi - pad / 2) * (1 - r) + (hi + 1) * r

    best = None
    for attempt in range(4 if a.get("auto", True) else 1):
        base = 0.05 + 0.13 * attempt
        progress.report("Suavizando la referencia" + (f" (intento {attempt + 1})" if attempt else ""), base)
        with span(NP, "referencia lisa y distancia a ella"):
            field, sdf = _reference(rho, weight, full, g, origin, q, sigma, target)
        with span(NP, "malla de control de cuadriláteros"):
            V, Q = _best_cage(field, sdf, g, origin, q)
        with span(NP, "superficie más lisa dentro de la holgura"):
            C, M, val, its = subd.fit(V, Q, field, lambda X: band(X)[0], lambda X: band(X)[1], iters=50,
                                      tick=lambda f: progress.report(f"Alisando dentro de la holgura, {100 * f:.0f} %", base + 0.1 * f))
            for more in range(3):
                nets = subd.polish((M @ C).reshape(-1, 4, 4, 3), Q, len(C))
                X = subd.points(nets).reshape(-1, 3)
                ins = outside(X) < -0.5 * g
                d = field(X[ins])
                under, over = max(0.0, lo - float(d.min())), max(0.0, float(d.max()) - hi)
                fits = under < 0.05 and (d < lo).mean() < 1e-3 and over < 0.35 * tol + 0.05
                # a few loose points: go on from here; many: the band is too tight for this much detail
                if fits or more == 2 or (d < lo).mean() > 0.01 or (d > hi).mean() > 0.02:
                    break
                C, M, val, _ = subd.fit(C, Q, field, lambda X: band(X)[0], lambda X: band(X)[1], iters=20)
        r = (under + 0.3 * over, under, over, nets, Q, len(C), d, sigma, sdf, ins)
        if best is None or r[0] < best[0]:
            best = r
        if fits:
            break
        sigma *= 1.25  # the band is too tight for the detail left in the reference
    _, under, over, nets, Q, nv, d, sigma, sdf, ins = best
    ang, pair = subd.edge_angles(nets, Q, nv)
    keep = ins.reshape(len(nets), -1).mean(1) > 0.5
    ang = ang[keep[pair].all(1)]
    special = np.array([len(p) == 6 for p in nets])
    smooth_edges = ~(special[pair].any(1))[keep[pair].all(1)]
    np.save(a["out"] + ".ref.npy", sdf.astype("<f4"))
    progress.report(f"Cosiendo {len(nets)} parches", 0.62)
    with span(OCC, "coser los parches en un sólido"):
        shape, pieces = _solids(_sew(nets))
    if a.get("design"):
        progress.report("Recortando con las caras exactas del espacio de diseño", 0.75)
        with span(OCC, "recortar con el espacio de diseño"):
            shape = brep.boolean(shape, brep.load(a["design"]), "intersect")
    progress.report("Guardando", 0.92)
    return shape, {
        "patches": len(nets), "pieces": pieces, "smooth_used": sigma, "reference": a["out"] + ".ref.npy",
        "gap_min_mm": float(d.min()), "gap_mean_mm": float(d.mean()), "gap_max_mm": float(d.max()), "outside_pct": float(100 * (d < lo).mean()),
        "angle_p95_deg": float(np.percentile(ang, 95)), "angle_max_deg": float(ang.max()), "g2_pct": float(100 * smooth_edges.mean()),
    }
