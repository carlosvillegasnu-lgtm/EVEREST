"""Fast assembly of the elastic stiffness. scikit-fem assembles element by element pair of basis functions in Python
(900 passes for quadratic tetrahedra); here the whole element matrix comes out of one tensor contraction per chunk of
elements, and chunks run on several threads (NumPy releases the interpreter while it computes). Same matrix as
scikit-fem's linear_elasticity, to rounding (checked in the tests).

For an isotropic material and scalar shape functions N_a with gradients g_a:
    K[(a,k),(b,l)] = ∫ λ g_a,k g_b,l + μ g_a,l g_b,k + μ δ_kl (g_a · g_b)
"""
import os
from concurrent.futures import ThreadPoolExecutor

import numpy as np
import scipy.sparse as sp
from skfem import Basis

from .trace import span

CHUNK = 12_000


def threads():
    return max(1, min(os.cpu_count() or 1, 16))


def _scalar_gradients(basis):
    """Gradients of the scalar shape functions (nb, 3, nel, nq) and the integration weights (nel, nq)."""
    se = basis.elem.elem  # the scalar element inside ElementVector
    sb = Basis(basis.mesh, se, quadrature=basis.quadrature)
    G = np.stack([sb.basis[a][0].grad for a in range(len(sb.basis))])
    return G, sb.dx


def _element_matrices(G, W, lam, mu, scale):
    """(nel, 3nb, 3nb) element stiffness, local dof i = 3a + k (scikit-fem's ElementVector order)."""
    nb = G.shape[0]
    A = np.einsum("akeq,bleq,eq->eabkl", G, G, W, optimize=True)  # ∫ g_a,k g_b,l
    tr = np.einsum("eabmm->eab", A)
    if np.ndim(lam):  # a material per element
        lam, mu = lam[:, None, None, None, None], mu[:, None, None, None, None]
    Ke = lam * A + mu * A.transpose(0, 1, 2, 4, 3)
    Ke[:, :, :, [0, 1, 2], [0, 1, 2]] += (mu * tr[:, :, :, None, None])[..., 0] if np.ndim(mu) else mu * tr[:, :, :, None]
    Ke = Ke.transpose(0, 1, 3, 2, 4).reshape(-1, 3 * nb, 3 * nb)
    if scale is not None:
        Ke *= scale[:, None, None]
    return Ke


def stiffness(basis, lam, mu, scale=None):
    """Global stiffness (CSR). scale: optional factor per element (densities of an optimisation, homogenised lattice)."""
    with span("EVEREST (ensamblado rápido)", f"rigidez en paralelo ({threads()} hilos)"):
        G, W = _scalar_gradients(basis)
        dofs = basis.element_dofs  # (3nb, nel)
        nel = dofs.shape[1]
        n = dofs.shape[0]
        chunks = [(s, min(s + CHUNK, nel)) for s in range(0, nel, CHUNK)]
        dT = dofs.T.astype(np.int32)

        def work(c):
            # each chunk becomes its own sparse matrix: memory stays at one chunk of element matrices per thread
            s, e = c
            m = (lam[s:e], mu[s:e]) if np.ndim(lam) else (lam, mu)
            Ke = _element_matrices(G[:, :, s:e], W[s:e], *m, None if scale is None else scale[s:e])
            d = dT[s:e]
            rows = np.repeat(d, n, axis=1).ravel()
            cols = np.tile(d, (1, n)).ravel()
            return sp.csr_matrix((Ke.ravel(), (rows, cols)), shape=(basis.N, basis.N))

        K = None
        with ThreadPoolExecutor(threads()) as ex:
            for Kc in ex.map(work, chunks):
                K = Kc if K is None else K + Kc
        return K


def mass(basis, rho, scale=None):
    """Consistent mass: ∫ ρ N_a N_b δ_kl (one order more than the stiffness)."""
    with span("EVEREST (ensamblado rápido)", "masa"):
        se = basis.elem.elem
        sb = Basis(basis.mesh, se, intorder=4)
        V = np.stack([sb.basis[a][0].value for a in range(len(sb.basis))])  # (nb, nel, nq)
        Me = np.einsum("aeq,beq,eq->eab", V, V, sb.dx) * rho
        if scale is not None:
            Me *= scale[:, None, None]
        nb = V.shape[0]
        full = np.zeros((Me.shape[0], 3 * nb, 3 * nb))
        for k in range(3):
            full[:, k::3, k::3] = Me
        d = basis.element_dofs.T.astype(np.int32)
        n = 3 * nb
        rows = np.repeat(d, n, axis=1).ravel()
        cols = np.tile(d, (1, n)).ravel()
        M = sp.csr_matrix((full.ravel(), (rows, cols)), shape=(basis.N, basis.N))
        M.sum_duplicates()
        return M
