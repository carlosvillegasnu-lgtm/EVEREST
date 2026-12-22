"""Cleans the connectivity of a closed quadrilateral mesh: fewer special vertices (those without four neighbours), with
two local operations, closing a quadrilateral along a diagonal and turning the edge shared by two of them."""
import numpy as np


class Quads:
    def __init__(self, V, Q, size):
        self.V = [np.array(p) for p in V]
        self.F = {i: list(map(int, q)) for i, q in enumerate(Q)}
        self.ring = [set() for _ in V]
        for i, q in self.F.items():
            for v in q:
                self.ring[v].add(i)
        self.size = size
        self.stamp = {}

    def val(self, v):
        return len(self.ring[v])

    def around(self, v):
        return {w for f in self.ring[v] for w in self.F[f]} - {v}

    @staticmethod
    def _n(p):
        n = np.cross(p[2] - p[0], p[3] - p[1])
        return n

    def _good(self, quads, ref, pos):
        """New quadrilaterals keep facing the same way, are not folded and stay of a sensible size."""
        for q in quads:
            p = [pos.get(v, self.V[v]) for v in q]
            n = self._n(p)
            ln = np.linalg.norm(n)
            if ln < 0.25 * self.size ** 2 or n @ ref < 0.55 * ln * np.linalg.norm(ref):
                return False
            for k in range(4):
                e, f = p[(k + 1) % 4] - p[k], p[k - 1] - p[k]
                le, lf = np.linalg.norm(e), np.linalg.norm(f)
                if le > 2.0 * self.size or le < 0.3 * self.size:
                    return False
                if np.cross(e, f) @ n < 0.3 * le * lf * ln:
                    return False
        return True

    # gain = drop of the sum of (valence - 4)²
    def collapse_gain(self, f, d):
        a, b, c, e = (self.F[f][(d + k) % 4] for k in range(4))
        va, vb, vc, ve = map(self.val, (a, b, c, e))
        if vb < 4 or ve < 4 or va + vc - 2 < 3 or va + vc - 2 > 5:
            return -99
        return ((va - 4) ** 2 + (vb - 4) ** 2 + (vc - 4) ** 2 + (ve - 4) ** 2
                - (va + vc - 6) ** 2 - (vb - 5) ** 2 - (ve - 5) ** 2)

    def collapse(self, f, d):
        a, b, c, e = (self.F[f][(d + k) % 4] for k in range(4))
        if self.ring[a] & self.ring[c] != {f} or (self.around(a) & self.around(c)) - {b, e}:
            return None
        mid = (self.V[a] + self.V[c]) / 2
        near = (self.ring[a] | self.ring[c]) - {f}
        ref = sum(self._n([self.V[v] for v in self.F[g]]) for g in near)
        new = {g: [a if v == c else v for v in self.F[g]] for g in near}
        if not self._good(new.values(), ref, {a: mid}):
            return None
        for v in self.F.pop(f):
            self.ring[v].discard(f)
        self.F.update(new)
        self.ring[a] |= self.ring[c]
        self.ring[c] = set()
        self.V[a] = mid
        return {a, b, e}

    def _hex(self, u, v):
        fs = [f for f in self.ring[u] & self.ring[v]]
        if len(fs) != 2:
            return None
        f1 = next((f for f in fs if self.F[f][(self.F[f].index(u) + 1) % 4] == v), None)
        if f1 is None:
            return None
        f2 = fs[0] if fs[1] == f1 else fs[1]
        q1, q2 = self.F[f1], self.F[f2]
        i, j = q1.index(u), q2.index(v)
        if q2[(j + 1) % 4] != u:
            return None
        return f1, f2, [u, q2[(j + 2) % 4], q2[(j + 3) % 4], v, q1[(i + 2) % 4], q1[(i + 3) % 4]]

    def turn_gain(self, h, s):
        u, v, p, q = h[0], h[3], h[s], h[s + 3]
        vu, vv, vp, vq = map(self.val, (u, v, p, q))
        if vu < 4 or vv < 4 or vp > 5 or vq > 5:
            return -99
        return ((vu - 4) ** 2 + (vv - 4) ** 2 + (vp - 4) ** 2 + (vq - 4) ** 2
                - (vu - 5) ** 2 - (vv - 5) ** 2 - (vp - 3) ** 2 - (vq - 3) ** 2)

    def turn(self, f1, f2, h, s):
        p, q = h[s], h[s + 3]
        if len(set(h)) != 6 or q in self.around(p):
            return None
        r = h[s:] + h[:s]
        a, b = [r[0], r[1], r[2], r[3]], [r[3], r[4], r[5], r[0]]
        ref = self._n([self.V[v] for v in self.F[f1]]) + self._n([self.V[v] for v in self.F[f2]])
        if not self._good((a, b), ref, {}):
            return None
        for f in (f1, f2):
            for v in self.F[f]:
                self.ring[v].discard(f)
        for f, w in ((f1, a), (f2, b)):
            self.F[f] = w
            for v in w:
                self.ring[v].add(f)
        return set(h)

    def sweep(self, rng, slack=0):
        """One pass over the special vertices; slack lets through moves that only carry them along (to meet others)."""
        done = 0
        for v in rng.permutation(len(self.V)):
            if self.val(v) in (0, 4):
                continue
            best = (slack, None)
            for f in list(self.ring[v]):
                for d in (0, 1):
                    g = self.collapse_gain(f, d) - 0.5
                    if g >= best[0] and (g > 0 or rng.random() < 0.5):
                        best = (g, ("c", f, d))
                q = self.F[f]
                for k in range(4):
                    h = self._hex(q[k], q[(k + 1) % 4])
                    if h is None:
                        continue
                    for s in (1, 2):
                        g = self.turn_gain(h[2], s)
                        if g >= best[0] and (g > 0 or rng.random() < 0.5):
                            best = (g, ("t", *h, s))
            if best[1] is None:
                continue
            m = best[1]
            r = self.collapse(m[1], m[2]) if m[0] == "c" else self.turn(*m[1:])
            done += r is not None
        return done

    def special(self):
        n = [len(r) for r in self.ring if r]
        return sum(k != 4 for k in n) / max(len(n), 1)

    def arrays(self):
        used = [i for i, r in enumerate(self.ring) if r]
        new = {v: k for k, v in enumerate(used)}
        return np.array([self.V[i] for i in used]), np.array([[new[v] for v in q] for q in self.F.values()])


def clean(V, Q, size, relax, rounds=12, seed=1):
    """relax(V, Q) moves the vertices back onto the surface between rounds. Keeps the best mesh found."""
    rng = np.random.default_rng(seed)
    best = None
    for r in range(rounds):
        m = Quads(V, Q, size)
        for _ in range(4):
            if not m.sweep(rng, 1):
                break
        if r < rounds - 2:
            m.sweep(rng, -0.5 if r % 2 else 0)
        V, Q = m.arrays()
        V = relax(V, Q)
        score = m.special()
        if best is None or score < best[0]:
            best = (score, V, Q)
    return best[1], best[2]
