"""Linear solvers. PARDISO (Intel MKL) factorises sparse symmetric systems on every core of the machine; it is used
when installed (x86-64), otherwise SuperLU (direct, one core) for small systems and PyAMG (iterative) for large ones."""
import os

import numpy as np
import scipy.sparse as sp

from .trace import span

try:
    from pypardiso import PyPardisoSolver
    HAVE_PARDISO = True
    if not os.environ.get("PYPARDISO_MKL_RT"):
        # pypardiso busca la biblioteca de MKL por todo el entorno en cada resolución (0,2 s cada vez): se busca una sola vez
        os.environ["PYPARDISO_MKL_RT"] = PyPardisoSolver().libmkl._name
except Exception:  # not installed, or MKL missing on this machine
    HAVE_PARDISO = False

LIB = "PARDISO (Intel MKL)"
# beyond this a direct factorisation of a 3D model needs too much memory: the iterative solver takes over
MAX_PARDISO_DOFS = int(os.environ.get("EVEREST_MAX_DIRECT_DOFS", 1_500_000))


def threads():
    return os.cpu_count() or 1


def use_pardiso(n):
    return HAVE_PARDISO and 0 < n <= MAX_PARDISO_DOFS


def spd_solve(K, f):
    """K symmetric positive definite (supports applied, or regularised). Factorises the upper triangle only."""
    with span(LIB, f"factorizar y resolver en paralelo ({threads()} hilos)"):
        s = PyPardisoSolver(mtype=2)
        try:
            return np.asarray(s.solve(sp.triu(K, format="csr"), np.asarray(f, dtype=float)))
        finally:
            s.free_memory(everything=True)


class SpdFactor:
    """One factorisation reused for many right-hand sides (shift-invert for modes)."""

    def __init__(self, A):
        self.A = sp.triu(A, format="csr")
        self.s = PyPardisoSolver(mtype=2)
        with span(LIB, f"factorizar en paralelo ({threads()} hilos)"):
            self.s.factorize(self.A)

    def solve(self, b):
        with span(LIB, "resolver con la factorización"):
            return np.asarray(self.s.solve(self.A, np.asarray(b, dtype=float)))

    def free(self):
        self.s.free_memory(everything=True)
