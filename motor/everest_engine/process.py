"""Process simulation of laser powder bed fusion by the inherent strain method, and a quick heat-accumulation map.

The build is a regular grid of cells: 0 empty, 1 part, 2 support (a homogenised, softer material). Cells are activated
in computational layers from the plate up; each new layer carries the inherent strain (the shrinkage a layer keeps
after it cools) and the structure is brought back to equilibrium with the plate clamped. Then, optionally, the part is
cut off the plate (the plate reactions are released) and the supports are removed (their forces on the part are
released). Linear elastic, small displacements: the usual "fast" process simulation. Its numbers scale with the
inherent strain, so one measured coupon calibrates it.

Units: mm, N, MPa.
"""
import numpy as np
import scipy.sparse as sp
import scipy.sparse.linalg as spla
import meshio
from .trace import span, traced
from . import solvers

from .io import write_field

G = 1 / np.sqrt(3)
LOCAL = np.array([(i, j, k) for k in (0, 1) for j in (0, 1) for i in (0, 1)])  # local node n = i + 2j + 4k


def _D(E, nu):
    lam = E * nu / ((1 + nu) * (1 - 2 * nu))
    mu = E / (2 * (1 + nu))
    D = np.zeros((6, 6))
    D[:3, :3] = lam
    D[np.arange(3), np.arange(3)] += 2 * mu
    D[3:, 3:] = np.eye(3) * mu
    return D


def _B(xi):
    """Strain–displacement matrix (6 × 24) of the unit cube at local point xi, Voigt order xx, yy, zz, yz, xz, xy."""
    dN = np.zeros((8, 3))
    for n, (i, j, k) in enumerate(LOCAL):
        f = [xi[0] if i else 1 - xi[0], xi[1] if j else 1 - xi[1], xi[2] if k else 1 - xi[2]]
        s = [1 if i else -1, 1 if j else -1, 1 if k else -1]
        dN[n] = [s[0] * f[1] * f[2], f[0] * s[1] * f[2], f[0] * f[1] * s[2]]
    B = np.zeros((6, 24))
    for n in range(8):
        x, y, z = dN[n]
        c = 3 * n
        B[0, c] = x; B[1, c + 1] = y; B[2, c + 2] = z
        B[3, c + 1] = z; B[3, c + 2] = y
        B[4, c] = z; B[4, c + 2] = x
        B[5, c] = y; B[5, c + 1] = x
    return B


def _element(nu, eps):
    """Unit-cube stiffness for E = 1 (scale by E·h) and the inherent-strain load (scale by E·h²), 2×2×2 Gauss."""
    D = _D(1.0, nu)
    pts = [(0.5 - G / 2, 0.5 + G / 2)]
    K = np.zeros((24, 24)); f = np.zeros(24)
    for a in pts[0]:
        for b in pts[0]:
            for c in pts[0]:
                B = _B((a, b, c))
                K += B.T @ D @ B / 8
                f += B.T @ D @ eps / 8
    Bc = _B((0.5, 0.5, 0.5))
    return K, f, Bc, D


class Grid:
    def __init__(self, labels, h):
        self.labels = labels
        self.nz, self.ny, self.nx = labels.shape
        self.h = h
        iz, iy, ix = np.nonzero(labels)
        self.cells = np.stack([ix, iy, iz], 1)
        self.kind = labels[iz, iy, ix]
        nx1, ny1 = self.nx + 1, self.ny + 1
        g = ((iz[:, None] + LOCAL[None, :, 2]) * ny1 + (iy[:, None] + LOCAL[None, :, 1])) * nx1 + (ix[:, None] + LOCAL[None, :, 0])
        self.gnodes, inv = np.unique(g.ravel(), return_inverse=True)
        self.conn = inv.reshape(g.shape)  # element → compact node
        self.nn = len(self.gnodes)
        gz = self.gnodes // (nx1 * ny1)
        rem = self.gnodes % (nx1 * ny1)
        self.nk = np.stack([rem % nx1, rem // nx1, gz], 1)  # node grid indices
        self.dofs = (3 * self.conn[:, :, None] + np.arange(3)[None, None, :]).reshape(len(self.cells), 24)

    def xyz(self, origin):
        return np.asarray(origin)[None, :] + self.nk * self.h


@traced("SciPy · sparse", "ensamblado")
def _assemble(dofs, Ke, scale, N):
    m = len(dofs)
    if m == 0:
        return sp.csr_matrix((N, N))
    I = np.repeat(dofs, 24, axis=1).ravel()
    J = np.tile(dofs, (1, 24)).ravel()
    V = (scale[:, None] * Ke.ravel()[None, :]).ravel()
    return sp.csr_matrix((V, (I, J)), shape=(N, N))


def _rigid(xyz, dofs_nodes, comp):
    x, y, z = (xyz[dofs_nodes, k] for k in range(3))
    B = np.zeros((len(comp), 6))
    for d in range(3):
        B[comp == d, d] = 1
    B[:, 3] = np.where(comp == 0, -y, np.where(comp == 1, x, 0))
    B[:, 4] = np.where(comp == 1, -z, np.where(comp == 2, y, 0))
    B[:, 5] = np.where(comp == 0, z, np.where(comp == 2, -x, 0))
    return B


def _solve(K, f, xyz_nodes, regularise=False):
    """K f restricted to the free dofs already. Direct for small systems, AMG-preconditioned CG otherwise."""
    n = K.shape[0]
    if n == 0:
        return np.zeros(0)
    if regularise:
        # free body: a tiny spring to the ground on every dof removes the rigid motions; the loads are self-balanced
        K = K + sp.identity(n, format="csr") * (1e-8 * K.diagonal().mean())
    if solvers.use_pardiso(n):
        return solvers.spd_solve(K, f)
    if n < 20_000:
        with span("SciPy · SuperLU", "resolver (directo)"):
            return spla.splu(K.tocsc(), permc_spec="MMD_AT_PLUS_A", diag_pivot_thresh=0.0, options={"SymmetricMode": True}).solve(f)
    import pyamg
    nodes = np.arange(n) // 3
    comp = np.arange(n) % 3
    B = _rigid(xyz_nodes, nodes, comp)
    # direct solve on the coarse level (the default pseudo-inverse is a dense SVD: slow when coarsening stalls)
    with span("PyAMG", "preparar multimalla"):
        ml = pyamg.smoothed_aggregation_solver(K, B=B, max_coarse=400, coarse_solver="splu")
    res = []
    with span("PyAMG", "resolver (gradiente conjugado)"):
        x = ml.solve(f, x0=np.zeros(n), tol=1e-8, accel="cg", maxiter=800, residuals=res)
    return x


def _surface(grid, mask_cells):
    """Outer faces of the cells in mask (labels-shaped bool), as triangles on grid node ids (global)."""
    nz, ny, nx = mask_cells.shape
    nx1, ny1 = nx + 1, ny + 1

    def gid(ix, iy, iz):
        return (iz * ny1 + iy) * nx1 + ix
    tris = []
    for axis in range(3):
        pad = [(0, 0)] * 3
        pad[2 - axis] = (1, 1)
        P = np.pad(mask_cells, pad)
        sl_a = [slice(None)] * 3; sl_b = [slice(None)] * 3
        sl_a[2 - axis] = slice(0, -1); sl_b[2 - axis] = slice(1, None)
        A, Bm = P[tuple(sl_a)], P[tuple(sl_b)]
        face = A != Bm
        z, y, x = np.nonzero(face)
        plus = A[z, y, x]  # the part is on the low side: normal +axis
        if axis == 0:
            a = gid(x, y, z); b = gid(x, y + 1, z); c = gid(x, y + 1, z + 1); d = gid(x, y, z + 1)
        elif axis == 1:
            a = gid(x, y, z); b = gid(x, y, z + 1); c = gid(x + 1, y, z + 1); d = gid(x + 1, y, z)
        else:
            a = gid(x, y, z); b = gid(x + 1, y, z); c = gid(x + 1, y + 1, z); d = gid(x, y + 1, z)
        q = np.stack([a, b, c, d], 1)
        q[~plus] = q[~plus][:, ::-1]
        tris.append(np.concatenate([q[:, [0, 1, 2]], q[:, [0, 2, 3]]]))
    return np.concatenate(tris) if tris else np.zeros((0, 3), dtype=np.int64)


def _nodal(grid, values, which):
    """Element values averaged to the compact nodes, over the elements in which."""
    acc = np.zeros(grid.nn); cnt = np.zeros(grid.nn)
    conn = grid.conn[which]
    np.add.at(acc, conn.ravel(), np.repeat(values, 8))
    np.add.at(cnt, conn.ravel(), 1)
    return np.where(cnt > 0, acc / np.maximum(cnt, 1), 0)


def _von_mises(s):
    return np.sqrt(0.5 * ((s[:, 0] - s[:, 1]) ** 2 + (s[:, 1] - s[:, 2]) ** 2 + (s[:, 2] - s[:, 0]) ** 2) + 3 * (s[:, 3] ** 2 + s[:, 4] ** 2 + s[:, 5] ** 2))


def simulate(a):
    labels = np.load(a["labels"]).astype(np.uint8)
    h = float(a["h"]); origin = np.array(a["origin"], dtype=float)
    E, nu = float(a["E"]), float(a["nu"])
    alpha = float(a.get("support_stiffness", 0.3))
    exy, ez = float(a["eps_xy"]), float(a.get("eps_z", 0.0))
    eps = np.array([exy, exy, ez, 0, 0, 0])
    layer_cells = max(1, int(a.get("layer_cells", 1)))
    grid = Grid(labels, h)
    if len(grid.cells) == 0:
        raise ValueError("No hay nada que simular")
    Ke1, fe1, Bc, D1 = _element(nu, eps)
    N = 3 * grid.nn
    xyz = grid.xyz(origin)
    Emat = np.where(grid.kind == 2, alpha * E, E)
    kscale = Emat * h
    fscale = Emat * h * h
    step_of = grid.cells[:, 2] // layer_cells
    nsteps = int(step_of.max()) + 1
    on_plate_node = grid.nk[:, 2] == 0
    if not on_plate_node[grid.conn.ravel()].any():
        raise ValueError("Nada toca la placa: añade soportes o baja la pieza hasta la placa")

    u = np.zeros(N)
    uref = np.zeros((len(grid.cells), 24))
    node_on = np.zeros(grid.nn, dtype=bool)
    K = sp.csr_matrix((N, N))
    rise = np.full(grid.nn, np.nan)
    rise_by_step = []
    for j in range(nsteps):
        new = np.nonzero(step_of == j)[0]
        if len(new) == 0:
            rise_by_step.append(0.0)
            continue
        uref[new] = u[grid.dofs[new]]
        K = K + _assemble(grid.dofs[new], Ke1, kscale[new], N)
        f = np.zeros(N)
        np.add.at(f, grid.dofs[new].ravel(), (fscale[new][:, None] * fe1[None, :]).ravel())
        node_on[grid.conn[new].ravel()] = True
        active_dofs = np.nonzero(np.repeat(node_on, 3))[0]
        fixed = np.repeat(node_on & on_plate_node, 3)
        free = active_dofs[~fixed[active_dofs]]
        du = _solve(K[free][:, free].tocsr(), f[free], xyz[free // 3])
        u[free] += du
        # what the recoater meets: the top of this computational layer, lifted above its nominal height
        ztop = min((j + 1) * layer_cells, grid.nz)
        top = np.unique(grid.conn[new][grid.nk[grid.conn[new], 2] == ztop])
        if len(top):
            rise[top] = u[3 * top + 2]
            rise_by_step.append(float(np.max(u[3 * top + 2])))
        else:
            rise_by_step.append(0.0)

    def internal(which, uu):
        """Element forces of the elements in which (sum over their nodes)."""
        idx = np.nonzero(which)[0]
        rel = uu[grid.dofs[idx]] - uref[idx]
        fe = kscale[idx][:, None] * (rel @ Ke1) - fscale[idx][:, None] * fe1[None, :]
        out = np.zeros(N)
        np.add.at(out, grid.dofs[idx].ravel(), fe.ravel())
        return out

    def stresses(which, uu):
        idx = np.nonzero(which)[0]
        rel = uu[grid.dofs[idx]] - uref[idx]
        strain = rel @ (Bc.T) / h - eps[None, :]
        return (strain @ D1) * Emat[idx][:, None]

    part = grid.kind == 1
    sup = grid.kind == 2
    u_build = u.copy()
    sup_vm = float(_von_mises(stresses(sup, u)).max() / max(alpha, 1e-6)) if sup.any() else 0.0
    part_dofs_mask = np.zeros(N, dtype=bool)
    part_dofs_mask[grid.dofs[part].ravel()] = True
    plate_dofs = np.repeat(node_on & on_plate_node, 3)

    released = bool(a.get("release_plate", True))
    if released:
        R = internal(np.ones(len(grid.cells), dtype=bool), u)
        dofs = np.nonzero(np.repeat(node_on, 3))[0]
        load = np.zeros(N)
        load[plate_dofs] = -R[plate_dofs]
        du = _solve(K[dofs][:, dofs].tocsr(), load[dofs], xyz[dofs // 3], regularise=True)
        u[dofs] += du
    u_cut = u.copy()

    removed = bool(a.get("remove_supports", True)) and sup.any()
    if removed:
        fS = internal(sup, u)
        Kp = _assemble(grid.dofs[part], Ke1, kscale[part], N)
        dofs = np.nonzero(part_dofs_mask)[0]
        fixed = plate_dofs if not released else np.zeros(N, dtype=bool)
        free = dofs[~fixed[dofs]]
        du = _solve(Kp[free][:, free].tocsr(), fS[free], xyz[free // 3], regularise=released)
        u[free] += du
    u_final = u.copy()

    # ---- results on the part surface
    vm_el = _von_mises(stresses(part, u_final))
    vm_nodes = _nodal(grid, vm_el, part)
    mask = labels == 1
    tris_g = _surface(grid, mask)
    pos = np.searchsorted(grid.gnodes, tris_g.ravel())
    used, tri_local = np.unique(pos, return_inverse=True)
    pts = xyz[used]
    U = lambda v: v.reshape(-1, 3)[used]
    fields = {
        "desplazamiento_final": U(u_final),
        "desplazamiento_en_placa": U(u_build),
        "desplazamiento_tras_corte": U(u_cut),
        "tension_residual": vm_nodes[used],
        "elevacion_rasqueta": np.nan_to_num(rise[used], nan=0.0),
        "u": U(u_final),
    }
    write_field(a["field"], pts, tri_local.reshape(-1, 3), fields)
    if a.get("vtu"):
        cells_part = grid.conn[part][:, [0, 1, 3, 2, 4, 5, 7, 6]]
        used_v, inv_v = np.unique(cells_part.ravel(), return_inverse=True)
        with span("meshio", "escribir VTU"):
          meshio.write(a["vtu"], meshio.Mesh(xyz[used_v], [("hexahedron", inv_v.reshape(-1, 8))],
                                           point_data={k: np.asarray(v.reshape(-1, 3)[used_v] if v.size == 3 * grid.nn else v[used_v]) for k, v in
                                                       {"desplazamiento_final": u_final, "desplazamiento_en_placa": u_build,
                                                        "desplazamiento_tras_corte": u_cut, "tension_residual": vm_nodes}.items()}))
    stage = a.get("grid_stage", "final")
    if a.get("ugrid"):
        chosen = {"final": u_final, "placa": u_build, "corte": u_cut}.get(stage, u_final).reshape(-1, 3)
        g = np.full(((grid.nz + 1) * (grid.ny + 1) * (grid.nx + 1), 3), np.nan, dtype=np.float32)
        pn = np.unique(grid.conn[part].ravel())
        g[grid.gnodes[pn]] = chosen[pn]
        np.save(a["ugrid"], g.reshape(grid.nz + 1, grid.ny + 1, grid.nx + 1, 3))

    pnodes = np.unique(grid.conn[part].ravel()) if part.any() else np.zeros(0, dtype=int)
    mag = lambda v: float(np.linalg.norm(v.reshape(-1, 3)[pnodes], axis=1).max()) if len(pnodes) else 0.0
    probes = []
    for p in a.get("probes", []):
        k = pnodes[np.argmin(np.linalg.norm(xyz[pnodes] - np.asarray(p)[None, :], axis=1))]
        probes.append({"final": u_final[3 * k:3 * k + 3].tolist(), "placa": u_build[3 * k:3 * k + 3].tolist(), "corte": u_cut[3 * k:3 * k + 3].tolist()})
    tol = float(a.get("recoater_mm", 0.1))
    return {
        "max_displacement_build_mm": mag(u_build),
        "max_displacement_cut_mm": mag(u_cut),
        "max_displacement_final_mm": mag(u_final),
        "max_residual_stress_mpa": float(vm_el.max()) if len(vm_el) else 0.0,
        "max_support_stress_mpa": sup_vm,
        "max_recoater_rise_mm": float(max(rise_by_step) if rise_by_step else 0.0),
        "recoater_risk_layers": int(sum(r > tol for r in rise_by_step)),
        "steps": nsteps, "elements": int(len(grid.cells)), "dofs": int(N),
        "probes": probes,
    }


def heat(a):
    """Heat accumulation index per part cell: how little material there is below it (in a downward cone, part and
    supports, the plate counts as full) to carry the heat away. 0 = well connected, 1 = nothing below."""
    from scipy.ndimage import uniform_filter
    labels = np.load(a["labels"]).astype(np.uint8)
    h = float(a["h"]); origin = np.array(a["origin"], dtype=float)
    depth = float(a.get("depth", 5.0)); tan = np.tan(np.radians(float(a.get("angle", 45.0))))
    ws = float(a.get("support_weight", 0.3))
    mat = (labels == 1).astype(np.float32) + ws * (labels == 2).astype(np.float32)
    nz, ny, nx = labels.shape
    n = max(1, int(round(depth / h)))
    acc = np.zeros_like(mat)
    for k in range(1, n + 1):
        r = int(round(k * tan))
        below = np.concatenate([np.ones((min(k, nz), ny, nx), dtype=np.float32), mat[:max(0, nz - k)]], axis=0)
        with span("SciPy · ndimage", "filtro del cono"):
            acc += uniform_filter(below, size=(1, 2 * r + 1, 2 * r + 1), mode="constant", cval=0.0)
    idx = np.clip(1 - acc / n, 0, 1)
    grid = Grid((labels == 1).astype(np.uint8), h)
    vals = idx[grid.cells[:, 2], grid.cells[:, 1], grid.cells[:, 0]]
    nodes = _nodal(grid, vals, np.ones(len(vals), dtype=bool))
    tris_g = _surface(grid, labels == 1)
    pos = np.searchsorted(grid.gnodes, tris_g.ravel())
    used, tri_local = np.unique(pos, return_inverse=True)
    xyz = grid.xyz(origin)
    write_field(a["field"], xyz[used], tri_local.reshape(-1, 3), {"acumulacion_calor": nodes[used]})
    thr = float(a.get("threshold", 0.5))
    return {"max_index": float(vals.max()) if len(vals) else 0.0, "risk_pct": float(100 * (vals > thr).mean()) if len(vals) else 0.0,
            "cells": int(len(vals))}
