"""Linear static and modal analysis. Units: mm, N, MPa, tonne/mm³ (so frequencies come out in Hz).

Two meshes:
  * exact B-rep parts → quadratic tetrahedra from gmsh (accurate, follows curved faces);
  * voxel parts (lattices, isogrids…) → hexahedra straight from the voxel occupancy (robust for any shape,
    stiffer than reality in bending unless there are several elements through the thickness).
Supports and loads come as triangles of the selected faces; FE boundary facets lying on them get the condition.
"""
import numpy as np
import meshio
import scipy.sparse.linalg as spla
from scipy.spatial import cKDTree
from skfem import (MeshTet, MeshHex, ElementTetP2, ElementHex1, ElementVector, Basis, FacetBasis,
                   BilinearForm, LinearForm, Functional, asm, condense, solve)
from skfem.helpers import dot
from skfem.models.elasticity import linear_elasticity, lame_parameters, linear_stress, sym_grad

from .io import read_tris, write_field
from .trace import span, traced
from . import solvers, fastasm


# ---------------------------------------------------------------- meshing

@traced("gmsh", "mallado de tetraedros")
def mesh_brep(brep_path, h, round_by=12, h_min=None, algorithm=1):
    import gmsh
    gmsh.initialize(["", "-noenv"])
    try:
        gmsh.option.setNumber("General.Terminal", 0)
        gmsh.option.setNumber("General.Verbosity", 0)
        gmsh.model.add("pieza")
        gmsh.model.occ.importShapes(brep_path)
        gmsh.model.occ.synchronize()
        gmsh.option.setNumber("Mesh.MeshSizeMax", h)
        gmsh.option.setNumber("Mesh.MeshSizeMin", h_min or h / 5)
        gmsh.option.setNumber("Mesh.MeshSizeFromCurvature", round_by)  # elements in a full turn
        gmsh.option.setNumber("Mesh.Algorithm3D", algorithm)
        gmsh.model.mesh.generate(3)
        tags, coords, _ = gmsh.model.mesh.getNodes()
        types, _, nodes = gmsh.model.mesh.getElements(3)
        if 4 not in list(types):
            raise ValueError("gmsh no ha generado tetraedros: ¿la forma es un sólido cerrado?")
        conn = np.array(nodes[list(types).index(4)], dtype=np.int64).reshape(-1, 4)
        index = {int(t): i for i, t in enumerate(tags)}
        p = coords.reshape(-1, 3)
        t = np.vectorize(index.get)(conn)
    finally:
        gmsh.finalize()
    used = np.unique(t)
    remap = -np.ones(len(p), dtype=np.int64)
    remap[used] = np.arange(len(used))
    return MeshTet(p[used].T, remap[t].T)


@traced("scikit-fem", "malla de hexaedros")
def mesh_voxels(occ, origin, h):
    """occ[z, y, x] booleans for cells of size h whose min corner is origin + (x, y, z)·h."""
    nz, ny, nx = occ.shape
    x = origin[0] + h * np.arange(nx + 1)
    y = origin[1] + h * np.arange(ny + 1)
    z = origin[2] + h * np.arange(nz + 1)
    m = MeshHex.init_tensor(x, y, z)
    c = m.p[:, m.t].mean(axis=1)
    ix = np.clip(((c[0] - origin[0]) / h).astype(int), 0, nx - 1)
    iy = np.clip(((c[1] - origin[1]) / h).astype(int), 0, ny - 1)
    iz = np.clip(((c[2] - origin[2]) / h).astype(int), 0, nz - 1)
    keep = occ[iz, iy, ix]
    if not keep.any():
        raise ValueError("La pieza no ocupa ninguna celda de la malla de cálculo")
    return m.remove_elements(np.nonzero(~keep)[0])


# ---------------------------------------------------------------- boundary conditions

def _closest_on_triangles(p, a, b, c):
    """Closest points on triangles (a, b, c) to points p, all (n, 3) row-aligned (Ericson 5.1.5, vectorised)."""
    ab, ac, ap = b - a, c - a, p - a
    d1, d2 = (ab * ap).sum(1), (ac * ap).sum(1)
    bp = p - b
    d3, d4 = (ab * bp).sum(1), (ac * bp).sum(1)
    cp = p - c
    d5, d6 = (ab * cp).sum(1), (ac * cp).sum(1)
    va, vb, vc = d3 * d6 - d5 * d4, d5 * d2 - d1 * d6, d1 * d4 - d3 * d2
    den = np.where(np.abs(va + vb + vc) < 1e-30, 1e-30, va + vb + vc)
    q = a + ab * (vb / den)[:, None] + ac * (vc / den)[:, None]
    # regions, from the last to the first so the earlier ones win
    m = (va <= 0) & (d4 - d3 >= 0) & (d5 - d6 >= 0)
    w = (d4 - d3) / np.where(m, (d4 - d3) + (d5 - d6), 1)
    q = np.where(m[:, None], b + (c - b) * w[:, None], q)
    m = (vb <= 0) & (d2 >= 0) & (d6 <= 0)
    w = d2 / np.where(m, d2 - d6, 1)
    q = np.where(m[:, None], a + ac * w[:, None], q)
    q = np.where(((d6 >= 0) & (d5 <= d6))[:, None], c, q)
    m = (vc <= 0) & (d1 >= 0) & (d3 <= 0)
    w = d1 / np.where(m, d1 - d3, 1)
    q = np.where(m[:, None], a + ab * w[:, None], q)
    q = np.where(((d3 >= 0) & (d4 <= d3))[:, None], b, q)
    q = np.where(((d1 <= 0) & (d2 <= 0))[:, None], a, q)
    return q


@traced("SciPy · KD-tree", "caras con condición")
def facets_on(mesh, tris_path, tol, outward=None):
    """Boundary facets lying on the selected triangles: centre within tol of one of them and facing the same way. With
    `outward` (the outward normal of every boundary facet) also on the same side: where two parts touch, only one of them."""
    tris = read_tris(tris_path)
    bf = mesh.boundary_facets()
    if len(tris) == 0 or len(bf) == 0:
        return np.array([], dtype=np.int64)
    fv = mesh.p[:, mesh.facets[:, bf]]                     # (3, nverts_per_facet, nf)
    centres = fv.mean(axis=1).T
    fn = np.cross(fv[:, 1].T - fv[:, 0].T, fv[:, 2].T - fv[:, 0].T)
    fn /= np.maximum(np.linalg.norm(fn, axis=1), 1e-30)[:, None]
    tn = np.cross(tris[:, 1] - tris[:, 0], tris[:, 2] - tris[:, 0])
    tn /= np.maximum(np.linalg.norm(tn, axis=1), 1e-30)[:, None]
    tc = tris.mean(axis=1)
    radius = np.linalg.norm(tris - tc[:, None, :], axis=2).max(axis=1)
    tree = cKDTree(tc)
    hit = np.zeros(len(bf), dtype=bool)
    reach = radius.max() + tol
    cands = tree.query_ball_point(centres, reach)
    rows, cols = [], []
    for i, cs in enumerate(cands):
        rows.extend([i] * len(cs)); cols.extend(cs)
    if not rows:
        return np.array([], dtype=np.int64)
    rows, cols = np.array(rows), np.array(cols)
    q = _closest_on_triangles(centres[rows], tris[cols, 0], tris[cols, 1], tris[cols, 2])
    d = np.linalg.norm(q - centres[rows], axis=1)
    same = np.abs((fn[rows] * tn[cols]).sum(1)) if outward is None else (outward[rows] * tn[cols]).sum(1)
    ok = (d <= tol) & (same > 0.8)
    hit[np.unique(rows[ok])] = True
    return bf[hit]


def _material(E, nu):
    lam, mu = lame_parameters(E, nu)
    return lam, mu


# ---------------------------------------------------------------- results

def _vm(s):
    sxx, syy, szz = s[0, 0], s[1, 1], s[2, 2]
    sxy, syz, sxz = s[0, 1], s[1, 2], s[0, 2]
    return np.sqrt(0.5 * ((sxx - syy) ** 2 + (syy - szz) ** 2 + (szz - sxx) ** 2) + 3 * (sxy ** 2 + syz ** 2 + sxz ** 2))


@traced("scikit-fem", "tensiones")
def _von_mises(basis, u, lam, mu):
    """Von Mises at the mesh vertices: evaluated at each element's corners and averaged over the elements that share
    the vertex (the "nodal" stress the safety factor is judged on, and the one the viewer paints). Also the raw peak at
    the integration points: well above the nodal one, a concentration the mesh does not resolve. And the strain energy
    density (½ σ:ε, mJ/mm³ = MPa) per element, averaged to the vertices: where the part works."""
    ui = basis.interpolate(u)
    eps = sym_grad(ui)
    s = linear_stress(lam, mu)(eps)  # (3, 3, nel, nqp)
    energy = 0.5 * np.einsum("ijeq,ijeq->eq", s, eps).mean(axis=1)
    gauss_max = float(_vm(s).max())
    m = basis.mesh
    corners = m.elem.refdom.p  # reference coordinates of the element vertices, in the order of mesh.t
    cb = Basis(m, basis.elem, quadrature=(corners, np.ones(corners.shape[1])))
    sc = linear_stress(lam, mu)(sym_grad(cb.interpolate(u)))
    vm_c = _vm(sc)  # (nel, nverts)
    acc = np.zeros(m.p.shape[1]); acc_e = np.zeros(m.p.shape[1]); cnt = np.zeros(m.p.shape[1])
    for k in range(m.t.shape[0]):
        np.add.at(acc, m.t[k], vm_c[:, k])
        np.add.at(acc_e, m.t[k], energy)
        np.add.at(cnt, m.t[k], 1)
    n = np.maximum(cnt, 1)
    nodal = acc / n
    return nodal, float(nodal.max()), acc_e / n, gauss_max


def _vertex_vectors(basis, u):
    """Displacement at the mesh vertices as (nverts, 3)."""
    return u[basis.nodal_dofs].T


def _surface(mesh):
    """Outer surface triangles, wound outward (for display)."""
    bf = mesh.boundary_facets()
    f = mesh.facets[:, bf].T
    owner = mesh.f2t[0, bf]
    cen = mesh.p[:, mesh.t[:, owner]].mean(axis=1).T
    tris = []
    for k, fv in enumerate(f):
        if len(fv) == 4:  # hex facet: order the quad around its centre before splitting
            pts = mesh.p[:, fv].T
            c = pts.mean(axis=0)
            n0 = np.cross(pts[1] - pts[0], pts[2] - pts[0])
            if np.linalg.norm(n0) < 1e-12:
                n0 = np.cross(pts[2] - pts[0], pts[3] - pts[0])
            n0 /= np.linalg.norm(n0)
            a = np.cross(n0, [1, 0, 0]) if abs(n0[0]) < 0.9 else np.cross(n0, [0, 1, 0])
            b = np.cross(n0, a)
            ang = np.arctan2((pts - c) @ b, (pts - c) @ a)
            fv = fv[np.argsort(ang)]
            cand = [[fv[0], fv[1], fv[2]], [fv[0], fv[2], fv[3]]]
        else:
            cand = [list(fv)]
        for tri in cand:
            pa, pb, pc = (mesh.p[:, i] for i in tri)
            n = np.cross(pb - pa, pc - pa)
            if np.dot(n, (pa + pb + pc) / 3 - cen[k]) < 0:
                tri = [tri[0], tri[2], tri[1]]
            tris.append(tri)
    return np.array(tris, dtype=np.int64)


def _cells(mesh):
    return [("tetra", mesh.t.T)] if isinstance(mesh, MeshTet) else [("hexahedron", mesh.t.T[:, [0, 2, 4, 1, 3, 6, 7, 5]])]


# ---------------------------------------------------------------- analyses

def _setup(args):
    kind = args["mesh"]["kind"]
    if kind == "brep":
        mesh = mesh_brep(args["mesh"]["brep"], args["mesh"]["h"])
        elem = ElementVector(ElementTetP2())
        tol = max(0.02, 0.05 * args["mesh"]["h"])
    else:
        g = args["mesh"]
        occ = np.load(g["occupancy"])
        mesh = mesh_voxels(occ, g["origin"], g["h"])
        elem = ElementVector(ElementHex1())
        tol = 0.75 * g["h"]
    # exact order for the stiffness of linear hexes / quadratic tets (gradients are degree 1)
    basis = Basis(mesh, elem, intorder=2)
    return mesh, basis, tol


def static(args):
    mesh, basis, tol = _setup(args)
    E, nu = args["E"], args["nu"]
    lam, mu = _material(E, nu)
    K = fastasm.stiffness(basis, lam, mu)
    fixed = facets_on(mesh, args["fixed"], tol)
    if len(fixed) == 0:
        raise ValueError("Ninguna cara de la malla coincide con la fijación")
    D = basis.get_dofs(facets=fixed).all()
    f = np.zeros(basis.N)
    loaded_area = 0.0
    for load in args.get("loads", []):
        lf = facets_on(mesh, load["tris"], tol)
        if len(lf) == 0:
            raise ValueError("Ninguna cara de la malla coincide con la carga")
        fb = FacetBasis(mesh, basis.elem, facets=lf)
        area = Functional(lambda w: 1.0 + 0 * w.x[0]).assemble(fb)
        loaded_area += area
        F = np.array(load.get("force", [0, 0, 0]), dtype=float)
        p = float(load.get("pressure", 0.0))
        tr = F / area

        @LinearForm
        def traction(v, w):
            n = w.n
            return (tr[0] - p * n[0]) * v[0] + (tr[1] - p * n[1]) * v[1] + (tr[2] - p * n[2]) * v[2]

        with span("scikit-fem", "cargas"):
            f += asm(traction, fb)
    if not f.any():
        raise ValueError("No hay carga: indica una fuerza o una presión")
    u = _solve(K, f, D, mesh, basis)
    # the supports must give back the load: sum of reactions against the applied force, per component
    react = K @ u - f
    applied = np.array([f[i].sum() for i in basis.split_indices()])
    reacted = np.array([react[np.intersect1d(i, D)].sum() for i in basis.split_indices()])
    balance = float(np.linalg.norm(applied + reacted) / max(np.linalg.norm(applied), 1e-12) * 100)
    vm_nodes, vm_max, energy, vm_gauss = _von_mises(basis, u, lam, mu)
    U = _vertex_vectors(basis, u)
    umag = np.linalg.norm(U, axis=1)
    fields = {"von_mises": vm_nodes, "energia_deformacion": energy, "desplazamiento": umag, "u": U}
    _write(mesh, fields, args)
    vol = Functional(lambda w: 1.0 + 0 * w.x[0]).assemble(Basis(mesh, ElementTetP2() if isinstance(mesh, MeshTet) else ElementHex1()))
    return {
        "max_von_mises_mpa": vm_max, "max_displacement_mm": float(umag.max()),
        "elements": int(mesh.t.shape[1]), "dofs": int(basis.N), "fixed_facets": int(len(fixed)),
        "loaded_area_mm2": loaded_area, "mesh_volume_mm3": float(vol),
        "applied_force_n": float(np.linalg.norm(applied)), "reaction_error_pct": balance, "max_von_mises_gauss_mpa": vm_gauss,
    }


def modal(args):
    mesh, basis, tol = _setup(args)
    E, nu, rho = args["E"], args["nu"], args["rho"]
    lam, mu = _material(E, nu)
    K = fastasm.stiffness(basis, lam, mu)

    M = fastasm.mass(basis, rho)  # one order more than the stiffness
    n = int(args.get("modes", 6))
    D = None
    if args.get("fixed"):
        fixed = facets_on(mesh, args["fixed"], tol)
        if len(fixed) == 0:
            raise ValueError("Ninguna cara de la malla coincide con la fijación")
        D = basis.get_dofs(facets=fixed).all()
    free = np.setdiff1d(np.arange(basis.N), D) if D is not None else np.arange(basis.N)
    if len(free) > 250_000:
        raise ValueError(f"Malla demasiado fina para el modal ({len(free):,} grados de libertad, máximo 250 000): aumenta el tamaño de elemento")
    Kc, Mc = K[free][:, free], M[free][:, free]
    rigid = 0 if D is not None else 6
    k = n + rigid
    vals, vecs = _shift_invert(Kc, Mc, k)
    order = np.argsort(vals)
    vals, vecs = vals[order], vecs[:, order]
    if rigid:
        # drop the rigid-body modes by value (near zero), not by count
        flex = vals > 1e-6 * vals.max()
        vals, vecs = vals[flex][:n], vecs[:, flex][:, :n]
    freqs = np.sqrt(np.maximum(vals, 0)) / (2 * np.pi)
    fields = {}
    for i in range(len(freqs)):
        full = np.zeros(basis.N)
        full[free] = vecs[:, i]
        U = _vertex_vectors(basis, full)
        U = U / max(np.abs(U).max(), 1e-30)
        fields[f"modo_{i + 1}"] = U
        fields[f"modo_{i + 1}_amplitud"] = np.linalg.norm(U, axis=1)
    _write(mesh, fields, args)
    return {"frequencies_hz": [float(x) for x in freqs], "elements": int(mesh.t.shape[1]), "dofs": int(basis.N)}


@traced("SciPy · ARPACK + SuperLU", "autovalores")
def _shift_invert(K, M, k):
    """Lowest eigenpairs by shift-invert Lanczos around a shift just below zero (a free part still factorises), then a
    block refinement (LOBPCG preconditioned with the same factorisation) seeded with those vectors and a few random
    ones. Lanczos alone can miss one of two equal eigenvalues (a square beam bends the same way in Y and Z); a block
    method finds both. The factorisation uses a symmetric minimum-degree ordering, which keeps 3D fill-in low."""
    shift = -1e-3 * K.diagonal().mean() / max(M.diagonal().mean(), 1e-30)
    A = (K - shift * M)
    if solvers.use_pardiso(K.shape[0]):
        fac = solvers.SpdFactor(A.tocsr())  # K − shift·M is positive definite: shift < 0
        solve, done = fac.solve, fac.free
    else:
        lu = spla.splu(A.tocsc(), permc_spec="MMD_AT_PLUS_A", diag_pivot_thresh=0.0, options={"SymmetricMode": True})
        solve, done = lu.solve, (lambda: None)
    op = spla.LinearOperator(K.shape, matvec=solve, matmat=lambda X: np.column_stack([solve(X[:, i]) for i in range(X.shape[1])]), dtype=float)
    try:
        vals, vecs = spla.eigsh(K, k=k, M=M, sigma=shift, OPinv=op, which="LM", tol=1e-9, ncv=min(K.shape[0] - 1, max(4 * k, 40)))
        nb = k + 3
        if K.shape[0] > 5 * nb:
            rng = np.random.default_rng(1)
            X = np.column_stack([vecs, rng.standard_normal((K.shape[0], nb - vecs.shape[1]))])
            import warnings
            with span("SciPy LOBPCG", "comprobar autovalores repetidos"), warnings.catch_warnings():
                warnings.simplefilter("ignore")
                lv, lx = spla.lobpcg(K, X, B=M, M=op, largest=False, tol=1e-6, maxiter=20)
            o = np.argsort(lv)[:k]
            # keep the block result when it found lower (missed) eigenvalues, else ARPACK's (more accurate)
            if np.any(lv[o] < np.sort(vals) * (1 - 1e-4)):
                vals, vecs = lv[o], lx[:, o]
        return vals, vecs
    finally:
        done()


def _rigid_modes(basis, free):
    """Six rigid-body modes on the free dofs: the near null space that makes AMG work for elasticity."""
    B = np.zeros((basis.N, 6))
    comp = _components(basis)
    x, y, z = basis.doflocs
    B[:, 0] = comp == 0
    B[:, 1] = comp == 1
    B[:, 2] = comp == 2
    B[:, 3] = np.where(comp == 0, -y, np.where(comp == 1, x, 0))
    B[:, 4] = np.where(comp == 1, -z, np.where(comp == 2, y, 0))
    B[:, 5] = np.where(comp == 0, z, np.where(comp == 2, -x, 0))
    return B[free]


def _components(basis):
    """Which displacement component (0, 1, 2) each dof carries. ElementVector interleaves the components."""
    comp = np.empty(basis.N, dtype=int)
    for d in range(3):
        comp[basis.element_dofs[d::3].ravel()] = d
    return comp


def _solve(K, f, D, mesh, basis):
    free = np.setdiff1d(np.arange(basis.N), D)
    Kf = K[free][:, free].tocsr()
    ff = f[free]
    u = np.zeros(basis.N)
    if solvers.use_pardiso(len(free)):
        u[free] = solvers.spd_solve(Kf, ff)
        return u
    if len(free) < 15_000:
        with span("SciPy · SuperLU", "resolver (directo)"):
            u[free] = spla.splu(Kf.tocsc(), permc_spec="MMD_AT_PLUS_A", diag_pivot_thresh=0.0, options={"SymmetricMode": True}).solve(ff)
        return u
    import pyamg
    with span("PyAMG", "preparar multimalla"):
        ml = pyamg.smoothed_aggregation_solver(Kf, B=_rigid_modes(basis, free), max_coarse=500)
    res = []
    with span("PyAMG", "resolver (gradiente conjugado)"):
        x = ml.solve(ff, tol=1e-8, accel="cg", maxiter=400, residuals=res)
    if res and res[-1] > 1e-6 * max(res[0], 1e-30):
        raise ValueError("El cálculo no ha convergido: revisa que la pieza esté bien sujeta (sin movimientos de sólido rígido)")
    u[free] = x
    return u


@traced("meshio", "escribir resultados")
def _write(mesh, fields, args):
    pts = mesh.p.T
    meshio.write(args["vtu"], meshio.Mesh(pts, _cells(mesh), point_data={k: np.asarray(v) for k, v in fields.items()}))
    write_field(args["field"], pts, _surface(mesh), fields)


# ---------------------------------------------------------------- results from other tools

def read_results(args):
    """Any file meshio reads (VTU, VTK, Abaqus .inp, Nastran…): point data, plus cell data averaged to the points."""
    with span("meshio", "leer resultados"):
        m = meshio.read(args["path"])
    from .io import boundary_triangles
    pts = np.asarray(m.points, dtype=float)
    if pts.shape[1] == 2:
        pts = np.c_[pts, np.zeros(len(pts))]
    scale = float(args.get("scale", 1.0))
    pts = pts * scale
    tris = boundary_triangles([(c.type, c.data) for c in m.cells])
    fields = {}
    for name, data in m.point_data.items():
        a = np.asarray(data, dtype=float)
        fields[name] = a if a.ndim == 1 else a[:, :3] if a.shape[1] >= 3 else a[:, 0]
    for name, blocks in m.cell_data.items():
        acc = np.zeros(len(pts)); cnt = np.zeros(len(pts))
        for cb, data in zip(m.cells, blocks):
            a = np.asarray(data, dtype=float)
            if a.ndim > 1:
                a = np.linalg.norm(a, axis=1)
            for k in range(cb.data.shape[1]):
                np.add.at(acc, cb.data[:, k], a)
                np.add.at(cnt, cb.data[:, k], 1)
        if cnt.any():
            fields.setdefault(name, acc / np.maximum(cnt, 1))
    for name in list(fields):
        a = fields[name]
        if a.ndim == 2:
            fields[name + "_magnitud"] = np.linalg.norm(a, axis=1)
    if not fields:
        raise ValueError("El fichero no tiene resultados (point data ni cell data)")
    write_field(args["field"], pts, tris, fields)
    return {"points": int(len(pts)), "fields": sorted(fields.keys()), "triangles": int(len(tris))}
