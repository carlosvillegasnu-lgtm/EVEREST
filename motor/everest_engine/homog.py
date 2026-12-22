"""Numerical homogenisation of TPMS sheet lattices: the stiffness of one periodic cell as a function of its relative
density. The cell is voxelised (n³ hexahedra, solid E = 1, voids nearly zero), the six unit macro-strains are applied
with periodic boundary conditions, and the average stress gives the effective elastic tensor C. The uniaxial modulus
is E* = 1/S₁₁ with S = C⁻¹ (these cells have cubic symmetry, so it is the same along X, Y and Z).

What EVEREST uses it for: a graded lattice becomes an equivalent material (E*/E of its local density) for quick
studies, before the detailed validation of the real geometry.
"""
import numpy as np
import scipy.sparse as sp
import scipy.sparse.linalg as spla

from . import solvers
from .process import _element, _B, _D, LOCAL
from .trace import span, traced

K2PI = 2 * np.pi


def tpms(kind, x, y, z):
    """Value and gradient (in cell units, period 1) of the TPMS level function."""
    X, Y, Z = K2PI * x, K2PI * y, K2PI * z
    sx, cx, sy, cy, sz, cz = np.sin(X), np.cos(X), np.sin(Y), np.cos(Y), np.sin(Z), np.cos(Z)
    if kind == "schwarz_p":
        f = cx + cy + cz; g = (-sx, -sy, -sz)
    elif kind == "diamond":
        f = sx * sy * sz + sx * cy * cz + cx * sy * cz + cx * cy * sz
        g = (cx * sy * sz + cx * cy * cz - sx * sy * cz - sx * cy * sz,
             sx * cy * sz - sx * sy * cz + cx * cy * cz - cx * sy * sz,
             sx * sy * cz - sx * cy * sz - cx * sy * sz + cx * cy * cz)
    elif kind == "neovius":
        f = 3 * (cx + cy + cz) + 4 * cx * cy * cz
        g = (-3 * sx - 4 * sx * cy * cz, -3 * sy - 4 * cx * sy * cz, -3 * sz - 4 * cx * cy * sz)
    else:  # gyroid
        f = sx * cy + sy * cz + sz * cx
        g = (cx * cy - sz * sx, -sx * sy + cy * cz, -sy * sz + cz * cx)
    gn = K2PI * np.sqrt(g[0] ** 2 + g[1] ** 2 + g[2] ** 2)
    return f, np.maximum(gn, 0.05 * K2PI)


def occupancy(kind, n, t_over_c):
    """Voxel centres of one cell inside a sheet of thickness t (in cell units)."""
    c = (np.arange(n) + 0.5) / n
    Z, Y, X = np.meshgrid(c, c, c, indexing="ij")
    f, g = tpms(kind, X, Y, Z)
    return np.abs(f / g) < t_over_c / 2


@traced("EVEREST (homogeneización)", "celda periódica")
def effective_tensor(occ, nu=0.3, e_void=1e-6):
    """6 × 6 effective tensor (Voigt, engineering shear) of a periodic voxel cell, for a solid of E = 1."""
    n = occ.shape[0]
    h = 1.0 / n
    Ke, _, Bc, D = _element(nu, np.zeros(6))
    iz, iy, ix = np.meshgrid(np.arange(n), np.arange(n), np.arange(n), indexing="ij")
    iz, iy, ix = iz.ravel(), iy.ravel(), ix.ravel()
    E = np.where(occ.ravel(), 1.0, e_void)
    conn = (((iz[:, None] + LOCAL[None, :, 2]) % n) * n + ((iy[:, None] + LOCAL[None, :, 1]) % n)) * n + ((ix[:, None] + LOCAL[None, :, 0]) % n)
    dofs = (3 * conn[:, :, None] + np.arange(3)[None, None, :]).reshape(-1, 24)
    N = 3 * n ** 3
    rows = np.repeat(dofs, 24, axis=1).ravel()
    cols = np.tile(dofs, (1, 24)).ravel()
    K = sp.csr_matrix(((E[:, None, None] * h * Ke[None]).ravel(), (rows, cols)), shape=(N, N))
    # one node fixed: a periodic cell has no rotation, only the three translations
    free = np.arange(3, N)
    Kf = K[free][:, free].tocsr()
    if solvers.use_pardiso(len(free)):
        fac = solvers.SpdFactor(Kf); solve, done = fac.solve, fac.free
    else:
        with span("SciPy · SuperLU", "factorizar"):
            lu = spla.splu(Kf.tocsc()); solve, done = lu.solve, (lambda: None)
    C = np.zeros((6, 6))
    Bu = _B((0.5, 0.5, 0.5))  # mean strain of a trilinear cube = its value at the centre
    try:
        for j in range(6):
            eps = np.zeros(6); eps[j] = 1.0
            fe = h * h * (Bu.T @ D @ eps)  # ∫ Bᵀ D ε̄ dV over one element of size h (E = 1)
            f = np.zeros(N)
            np.add.at(f, dofs.ravel(), (-E[:, None] * fe[None, :]).ravel())
            u = np.zeros(N)
            u[free] = solve(f[free])
            strain = eps[None, :] + (u[dofs] @ Bu.T) / h        # (nel, 6)
            C[:, j] = (E[:, None] * (strain @ D.T)).sum(0) * h ** 3
    finally:
        done()
    return C


def homogenize(args):
    """Table of one cell type: thickness/cell → relative density → E*/E, G*/E, and a power-law fit E*/E = C·ρⁿ."""
    kind = args.get("type", "gyroid")
    n = int(args.get("n", 36))
    ratios = args.get("ratios", [0.05, 0.08, 0.12, 0.17, 0.24])
    nu = float(args.get("nu", 0.3))
    rows = []
    for r in ratios:
        occ = occupancy(kind, n, r)
        rho = float(occ.mean())
        C = effective_tensor(occ, nu)
        S = np.linalg.inv(C)
        rows.append({"t_over_c": r, "rho": rho, "E_rel": float(1 / S[0, 0]), "G_rel": float(1 / S[5, 5]), "nu": float(-S[0, 1] / S[0, 0])})
    rho = np.array([x["rho"] for x in rows]); er = np.array([x["E_rel"] for x in rows])
    nexp, logc = np.polyfit(np.log(rho), np.log(er), 1)
    # relative density from thickness/cell: ρ ≈ a·(t/c) + b·(t/c)² (sheets get denser than linear as they thicken)
    tc = np.array([x["t_over_c"] for x in rows])
    b, a = np.polyfit(tc, rho / tc, 1)
    return {"type": kind, "n": n, "rows": rows, "fit_C": float(np.exp(logc)), "fit_n": float(nexp), "rho_a": float(a), "rho_b": float(b)}
