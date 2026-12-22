"""Manifold network model (tramo 6): pressure drop and flow split of a routed manifold, and the channel diameters
that minimise the pressure drop or even out the flow between the outlets.

The manifold is a tree of straight segments. Segments used by the same set of outlets share a diameter (a group: the
trunk, each branch, each partly shared run). Along each route from the inlet to an outlet the static pressure falls by
friction (Darcy–Weisbach with Churchill's 1977 friction factor, valid laminar, transitional and turbulent), bends at the
polyline corners (K = 1 − cos θ, a mitred corner) and splits (K = 0.5 on the branch leaving). All outlets are at the
same pressure, which fixes how the flow splits. Smooth sections (teardrop, diamond) are taken as round of the same
diameter; the CFD of the final fluid is the check.
"""
import math

import numpy as np
from scipy.optimize import minimize, fsolve


def churchill(re, rel_rough=0.0):
    re = max(re, 1e-9)
    a = (2.457 * math.log(1 / ((7 / re) ** 0.9 + 0.27 * rel_rough))) ** 16
    b = (37530 / re) ** 16
    return 8 * ((8 / re) ** 12 + 1 / (a + b) ** 1.5) ** (1 / 12)


class Net:
    def __init__(self, paths, rho, mu, rough_mm=0.0):
        self.rho, self.mu, self.rough = rho, mu, rough_mm / 1000
        key = lambda p: tuple(np.round(np.asarray(p, float), 4))
        segs = {}
        for j, path in enumerate(paths):
            for a, b in zip(path[:-1], path[1:]):
                k = (key(a), key(b))
                if k[0] == k[1]:
                    continue
                segs.setdefault(k, set()).add(j)
        self.n = len(paths)
        self.seg_keys = list(segs)
        self.owners = [frozenset(segs[k]) for k in self.seg_keys]
        self.groups = sorted(set(self.owners), key=lambda s: (-len(s), sorted(s)))
        self.gidx = {g: i for i, g in enumerate(self.groups)}
        self.L = np.array([np.linalg.norm(np.subtract(b, a)) / 1000 for a, b in self.seg_keys])  # m
        self.sg = np.array([self.gidx[o] for o in self.owners])
        # each route as segment indices in order, with the corner angles and splits between them
        index = {k: i for i, k in enumerate(self.seg_keys)}
        self.routes = []
        for j, path in enumerate(paths):
            ids, ang = [], []
            pts = [key(p) for p in path]
            for a, b in zip(pts[:-1], pts[1:]):
                if a != b:
                    ids.append(index[(a, b)])
            for s0, s1 in zip(ids[:-1], ids[1:]):
                a0, b0 = map(np.asarray, self.seg_keys[s0]); a1, b1 = map(np.asarray, self.seg_keys[s1])
                t0 = (b0 - a0) / np.linalg.norm(b0 - a0); t1 = (b1 - a1) / np.linalg.norm(b1 - a1)
                ang.append(math.acos(max(-1.0, min(1.0, float(t0 @ t1)))))
            self.routes.append((ids, ang))

    def label(self, g):
        if len(g) == self.n:
            return "Tronco"
        if len(g) == 1:
            return f"Salida {next(iter(g)) + 1}"
        return "Común a " + ", ".join(str(j + 1) for j in sorted(g))

    def drops(self, D, Q):
        """Pressure drop (Pa) of each route for group diameters D (m) and outlet flows Q (m³/s)."""
        out = []
        for j, (ids, ang) in enumerate(self.routes):
            dp = 0.0
            for k, s in enumerate(ids):
                d = D[self.sg[s]]
                q = sum(Q[o] for o in self.owners[s])
                A = math.pi * d * d / 4
                v = q / A
                re = self.rho * abs(v) * d / self.mu
                f = churchill(re, self.rough / d)
                dyn = self.rho * v * v / 2
                dp += f * self.L[s] / d * dyn
                if k > 0:
                    dp += (1 - math.cos(ang[k - 1])) * dyn
                    if self.owners[s] != self.owners[ids[k - 1]]:
                        dp += 0.5 * dyn  # split
            out.append(dp)
        return np.array(out)

    def split(self, D, Qin):
        """Outlet flows with every outlet at the same pressure."""
        if self.n == 1:
            return np.array([Qin]), self.drops(D, [Qin])
        def res(x):
            Q = np.abs(x) * Qin
            dp = self.drops(D, Q)
            return np.concatenate([(dp[1:] - dp[0]) / max(dp.mean(), 1e-12), [Q.sum() / Qin - 1]])
        x = fsolve(res, np.full(self.n, 1.0 / self.n), xtol=1e-10)
        Q = np.abs(x) * Qin
        return Q, self.drops(D, Q)

    def fluid_volume(self, D):
        return float(sum(self.L[s] * math.pi * D[self.sg[s]] ** 2 / 4 for s in range(len(self.L))))


def _net(args):
    rho, mu = float(args["rho"]), float(args["mu"])
    return Net(args["paths"], rho, mu, float(args.get("roughness_mm", 0.0)))


def analyze(args):
    net = _net(args)
    D = np.full(len(net.groups), float(args["d_mm"]) / 1000)
    for g, d in (args.get("group_d") or {}).items():
        for i, gg in enumerate(net.groups):
            if net.label(gg) == g:
                D[i] = float(d) / 1000
    return _report(net, D, float(args["flow_l_min"]) / 60000)


def _report(net, D, Qin):
    Q, dp = net.split(D, Qin)
    rho, mu = net.rho, net.mu
    groups = []
    for i, g in enumerate(net.groups):
        q = sum(Q[o] for o in g)
        v = q / (math.pi * D[i] ** 2 / 4)
        groups.append({"name": net.label(g), "d_mm": D[i] * 1000, "velocity_m_s": v, "reynolds": rho * v * D[i] / mu,
                       "length_mm": float(net.L[net.sg == i].sum() * 1000)})
    return {"pressure_drop_pa": float(dp.mean()), "outlets": [{"name": f"Salida {j + 1}", "flow_l_min": float(Q[j] * 60000),
            "share_pct": float(Q[j] / Qin * 100), "pressure_drop_pa": float(dp[j])} for j in range(net.n)],
            "groups": groups, "fluid_volume_mm3": net.fluid_volume(D) * 1e9,
            "max_imbalance_pct": float((Q.max() - Q.min()) / (Qin / net.n) * 100),
            # diameter of every segment of every route, in the order of the routes (to draw the channels)
            "route_d_mm": [[float(D[net.sg[s]] * 1000) for s in ids] for ids, _ in net.routes]}


def optimize(args):
    """Group diameters within [d_min, d_max] that minimise the pressure drop with every outlet within split_tol of its
    equal share («perdida»), or the flow imbalance between outlets («reparto»); the fluid volume at most vol_max (×) the
    starting one."""
    net = _net(args)
    Qin = float(args["flow_l_min"]) / 60000
    d0 = float(args["d_mm"]) / 1000
    lo, hi = float(args["d_min_mm"]) / 1000, float(args["d_max_mm"]) / 1000
    D0 = np.full(len(net.groups), min(max(d0, lo), hi))
    V0 = net.fluid_volume(np.full(len(net.groups), d0)) * float(args.get("vol_max", 1.0))
    mode = args.get("mode", "perdida")
    base = _report(net, D0, Qin)
    dp0 = max(base["pressure_drop_pa"], 1e-9)

    def obj(z):
        D = np.exp(z)
        Q, dp = net.split(D, Qin)
        if mode == "reparto":
            return float(((Q - Qin / net.n) / (Qin / net.n)) ** 2 @ np.ones(net.n)) * 100 + 0.01 * float(dp.mean()) / dp0
        return float(dp.mean()) / dp0

    cons = [{"type": "ineq", "fun": lambda z: 1 - net.fluid_volume(np.exp(z)) / V0}]
    if mode == "perdida" and net.n > 1:
        # every outlet keeps its share of the flow within the tolerance (else the optimum would starve a branch)
        tol = float(args.get("split_tol", 0.1))
        def share(z):
            Q, _ = net.split(np.exp(z), Qin)
            dev = Q / (Qin / net.n) - 1
            return np.concatenate([tol - dev, tol + dev])
        cons.append({"type": "ineq", "fun": share})
    r = minimize(obj, np.log(D0), method="SLSQP", bounds=[(math.log(lo), math.log(hi))] * len(D0), constraints=cons,
                 options={"maxiter": 200, "ftol": 1e-10})
    D = np.exp(r.x)
    out = _report(net, D, Qin)
    out.update({"initial": base, "converged": bool(r.success), "message": str(r.message), "mode": mode})
    return out
