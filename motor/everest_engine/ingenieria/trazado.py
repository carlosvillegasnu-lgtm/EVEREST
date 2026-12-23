"""Trazado de la red en el sistema de la placa de fabricación (z = dirección de construcción, placa en z = 0).

Un tramo solo puede ser horizontal (y entonces se apoya en la placa con un alma) o subir a 45° o más (y entonces se
sostiene solo). La fabricación no se comprueba al final: es lo que define qué recorridos existen. Con esa norma se
prueban varias topologías, se colocan los nudos para minimizar pérdida de carga y masa, y se equilibran los diámetros.
"""
import itertools
import math
import multiprocessing
import os
from concurrent.futures import ProcessPoolExecutor
from concurrent.futures.process import BrokenProcessPool

import numpy as np
from scipy.optimize import differential_evolution, minimize

from . import fabricacion as fab
from . import fisica as fis

MURO = 1e3


def _norma(v):
    return math.sqrt(float(v @ v))


def _u(v):
    n = _norma(v)
    return v / n if n > 1e-12 else v * 0


def inclinacion(e):
    return math.degrees(math.asin(min(1.0, abs(float(e[2])))))


def angulo(a, b):
    return math.degrees(math.acos(max(-1.0, min(1.0, float(a @ b)))))


# ---------------------------------------------------------------- recorridos permitidos

def ruta(A, B, n, R, amin, recto=0.5):
    """Puntos de A (nudo) a B (base de una boca que mira hacia n), con el último trozo sobre el eje de la boca y, tras el codo
    a una boca vertical, al menos «recto» mm derechos."""
    D = B - A
    if abs(n[2]) > 0.5:
        h = math.hypot(D[0], D[1])
        v = D[2] * n[2]
        if h < 1e-6:
            return [A, B]
        u = np.array([D[0] / h, D[1] / h, 0.0])
        t45 = math.tan(math.radians(amin))
        # directo: recto con la inclinación que salga y codo bajo la boca
        c = R * 0.5
        for _ in range(4):
            a = math.atan2(max(v - c, 1e-6), h)
            c = R * math.tan((math.pi / 2 - a) / 2) + recto
        if (v - c) / h >= t45 - 1e-9:
            return [A, B - n * c, B]
        # tumbado por la placa y luego a 45°
        c = R * math.tan(math.radians((90 - amin) / 2)) + recto
        sube = (v - c) / t45
        if sube > 2.2 * R and h - sube > 0.5 * R:
            return [A, A + u * (h - sube), B - n * c, B]
        return [A, np.array([B[0], B[1], A[2]]), B]
    # boca lateral
    lat = D - n * (D @ n)
    if np.linalg.norm(lat) < 1e-6:
        return [A, B]
    if abs(lat[2]) < 1e-6:                                   # todo en el plano horizontal
        avance = float(D @ n)
        l = float(np.linalg.norm(lat))
        c = R * 0.6 + 0.5
        for _ in range(4):
            a = math.atan2(l, max(avance - c, 1e-6))
            c = R * math.tan(a / 2) + 0.5
        return [A, B - n * c, B]
    v = abs(D[2])
    c = R * math.tan(math.radians(amin / 2)) + 0.5
    C = B - n * c
    d = C - A
    h = math.hypot(d[0], d[1])
    if h < 1e-6 or v / h >= math.tan(math.radians(amin)) - 1e-9:
        return [A, C, B]
    # sube (o baja) a 45° en la dirección de la boca y el resto en horizontal
    m = v / math.tan(math.radians(amin))
    E = C - n * m
    E = np.array([E[0], E[1], A[2]])
    return [A, E, C, B] if np.linalg.norm(E - A) > 1e-6 else [A, C, B]


def ruta_libre(A, B, amin):
    D = B - A
    h, v = math.hypot(D[0], D[1]), abs(D[2])
    if v < 1e-6 or h < 1e-6 or v / h >= math.tan(math.radians(amin)) - 1e-9:
        return [A, B]
    u = np.array([D[0] / h, D[1] / h, 0.0])
    m = v / math.tan(math.radians(amin))
    return [A, A + u * (h - m), B]


def dist_segmentos(a, b, c, d):
    """Distancia mínima entre dos segmentos."""
    u, v, w = b - a, d - c, a - c
    A, B, C, D, E = u @ u, u @ v, v @ v, u @ w, v @ w
    den = A * C - B * B
    s = min(1.0, max(0.0, (B * E - C * D) / den)) if den > 1e-9 * A * C + 1e-12 else 0.0
    t = (B * s + E) / C if C > 1e-12 else 0.0
    if t < 0:
        t, s = 0.0, min(1.0, max(0.0, -D / A)) if A > 1e-12 else 0.0
    elif t > 1:
        t, s = 1.0, min(1.0, max(0.0, (B - D) / A)) if A > 1e-12 else 0.0
    return float(np.linalg.norm(w + u * s - v * t))


def dist_lote(a, b, c, d):
    """dist_segmentos para muchas parejas a la vez."""
    u, v, w = b - a, d - c, a - c
    A, B, C = (u * u).sum(1), (u * v).sum(1), (v * v).sum(1)
    D, E = (u * w).sum(1), (v * w).sum(1)
    den = A * C - B * B
    par = den <= 1e-9 * A * C + 1e-12
    A_, C_ = np.maximum(A, 1e-12), np.maximum(C, 1e-12)
    s = np.where(par, 0.0, np.clip((B * E - C * D) / np.where(par, 1.0, den), 0, 1))
    t = np.where(C > 1e-12, (B * s + E) / C_, 0.0)
    s = np.where(t < 0, np.clip(-D / A_, 0, 1), np.where(t > 1, np.clip((B - D) / A_, 0, 1), s))
    s = np.where(A > 1e-12, s, 0.0)
    t = np.clip(t, 0, 1)
    return np.sqrt(((w + u * s[:, None] - v * t[:, None]) ** 2).sum(1))


# ---------------------------------------------------------------- topologías

def topologias(n, orden):
    """Árboles candidatos como listas anidadas de índices de salida (en el orden en que están colocadas)."""
    o = list(orden)
    if n == 1:
        return {"directo": o[0]}
    t = {"estrella": o}
    if n >= 3:
        def bin_(l):
            return l[0] if len(l) == 1 else [bin_(l[: (len(l) + 1) // 2]), bin_(l[(len(l) + 1) // 2:])]

        def cad(l):
            return l[0] if len(l) == 1 else [l[0], cad(l[1:])]
        t["arbol"] = bin_(o)
        t["tronco"] = cad(o)
        t["tronco inverso"] = cad(o[::-1])
    if n >= 5:
        m = (n + 1) // 2
        t["dos estrellas"] = [o[:m], o[m:] if n - m > 1 else o[m]]
    return t


class Red:
    """Árbol de tramos. Tramo 0: de la entrada al primer nudo. Los demás salen de su nudo hacia otro nudo o una salida."""

    def __init__(self, arbol, bocas, q):
        self.tramos, self.padres = [], []       # tramo: (nudo origen o None, ("n", j) | ("s", i))
        self.nudos = 0
        self.q = []

        def visita(t, origen):
            if isinstance(t, int):
                self.tramos.append((origen, ("s", t)))
                self.q.append(q[t])
                return q[t]
            j = self.nudos
            self.nudos += 1
            k = len(self.tramos)
            self.tramos.append((origen, ("n", j)))
            self.q.append(0.0)
            self.padres.append(k)
            s = sum(visita(h, j) for h in t)
            self.q[k] = s
            return s
        visita(arbol, None)
        self.q = np.array(self.q)
        self.bocas = bocas
        self.hijos = [[k for k, (o, _) in enumerate(self.tramos) if o == j] for j in range(self.nudos)]

    def camino(self, i):
        """Tramos que recorre el agua hasta la salida i."""
        k = next(k for k, (_, d) in enumerate(self.tramos) if d == ("s", i))
        c = [k]
        while self.tramos[k][0] is not None:
            k = self.padres[self.tramos[k][0]]
            c.append(k)
        return c[::-1]


# ---------------------------------------------------------------- problema

class Problema:
    codo_vivo = None                                         # en mecanizado, los codos son cruces de taladros

    def __init__(self, enc, perfil, bocas, obstaculos, anclajes, caja, cal=None):
        self.e, self.p, self.bocas, self.obst, self.ancl, self.caja = enc, perfil, bocas, obstaculos, anclajes, np.asarray(caja, float)
        self.cal = cal or {}
        q = enc["caudal_l_min"] / 60000
        n = len(bocas) - 1
        pesos = np.array([b.get("reparto", 1.0) for b in bocas[1:]], float)
        self.q = q * pesos / pesos.sum()
        self.rho, self.mu = enc["fluido"]["rho"], enc["fluido"]["mu"]
        self.ks = fab.rugosidad_equivalente(perfil["rugosidad_um"], perfil["ks_por_ra"])
        self.amin = perfil["angulo_min"]
        P = np.array([b["pos"] for b in bocas[1:]])
        eje = int(np.argmax(np.ptp(P, axis=0))) if n > 1 else 0
        otro = np.argsort(np.ptp(P, axis=0))[::-1]
        self.orden = [int(i) for i in np.lexsort((P[:, otro[2]], P[:, otro[1]], P[:, eje]))]
        self.material = perfil["mat"]
        self.adm = fis.tension_admisible(self.material["sy"], self.material["su"], enc["seguridad"], enc["temperatura_c"], self.material["T_max"])
        self.p_mpa = enc["presion_bar"] / 10
        self.compacto = False                                # nudos más cortos: solo si con los normales no cabe
        self.f_roz = 1.0                                     # solo se toca al comparar con el CFD (ver bucle.SESGO_CFD)

    def grupos_libres(self):
        """Bocas laterales cuya altura no se ha pedido: la entrada por un lado y las salidas, todas a la vez, por otro."""
        g = [[i for i in r if self.bocas[i].get("altura_libre") and abs(self.bocas[i]["dir"][2]) < 0.5] for r in ([0], range(1, len(self.bocas)))]
        return [x for x in g if x]

    def fijar_alturas(self, zs):
        for g, z in zip(self.grupos_libres(), zs):
            for i in g:
                self.bocas[i]["pos"] = np.array([self.bocas[i]["pos"][0], self.bocas[i]["pos"][1], float(z)])

    def limites_d(self, red, k):
        """Diámetro mínimo (velocidad y proceso) y máximo (la boca) del tramo."""
        lo = max(fis.diametro_por_velocidad(red.q[k], self.e["velocidad_max"]), fab.canal_minimo(0.0, self.p["canal_min"]))
        hi = 1.7 * fis.diametro_por_velocidad(red.q[k], 0.6 * self.e["velocidad_max"])
        o, d = red.tramos[k]
        if o is None:
            hi = min(hi, self.bocas[0]["d_canal_max"])
        if d[0] == "s":
            hi = min(hi, self.bocas[1 + d[1]]["d_canal_max"])
        return lo, max(hi, lo)

    def pared(self, d, K=1.0):
        return max(fis.espesor_por_presion(self.p_mpa, d / 2, self.adm, K), self.p["pared_min"])

    def alto_nudo(self, r):
        """Altura mínima de un nudo: el canal se ensancha en él (hasta un 25 %) y debajo tiene que quedar pared."""
        return 1.3 * r + self.pared(2 * r, 1.5) + 0.3

    def base_boca(self, b, d, t):
        """Punto donde acaba la boca (rosca y cono) y empieza el tramo."""
        n = np.asarray(b["dir"], float)
        cono = max(b["d_boca"] / 2 - d / 2 - t, b["d_taladro"] / 2 - d / 2, 0.5)
        return np.asarray(b["pos"], float) - n * (b["prof"] + cono), cono

    def recto(self, d):
        """Recta mínima tras un codo hacia la vertical: la que necesita un canal en gota para volver a ser redondo."""
        return 0.45 * d if d > self.p.get("d_circular_max", 1e9) else 0.5

    # -------- geometría de los ejes para unas posiciones de nudo y unos diámetros
    def ejes(self, red, N, d):
        out = []
        for k, (o, dest) in enumerate(red.tramos):
            t = self.pared(d[k])
            R = max(1.5 * d[k], d[k] / 2 + t + 1.0)
            recto = self.recto(d[k])
            if o is None and dest[0] == "s":                 # directo: de la entrada a la salida
                a, _ = self.base_boca(self.bocas[0], d[k], t)
                b, _ = self.base_boca(self.bocas[1 + dest[1]], d[k], t)
                n = np.asarray(self.bocas[0]["dir"], float)
                A = a - n * (R + 0.5 + recto)
                pts = [a, A] + ruta(A, b, np.asarray(self.bocas[1 + dest[1]]["dir"], float), R, self.amin, recto)[1:]
            elif o is None:
                b, _ = self.base_boca(self.bocas[0], d[k], t)
                pts = ruta(N[dest[1]], b, np.asarray(self.bocas[0]["dir"], float), R, self.amin, recto)[::-1]
            elif dest[0] == "n":
                pts = ruta_libre(N[o], N[dest[1]], self.amin)
            else:
                b, _ = self.base_boca(self.bocas[1 + dest[1]], d[k], t)
                pts = ruta(N[o], b, np.asarray(self.bocas[1 + dest[1]]["dir"], float), R, self.amin, recto)
            out.append(([np.asarray(p, float) for p in pts], R, t))
        return out

    def zona_nudo(self, red, E, d, j):
        """Longitud de la parte orgánica del nudo: hasta donde los tubos ya se han separado."""
        dirs, ro = [], []
        k = red.padres[j]
        pts, _, t = E[k]
        dirs.append(_u(pts[-2] - pts[-1])); ro.append(d[k] / 2 + t)
        for h in red.hijos[j]:
            pts, _, t = E[h]
            dirs.append(_u(pts[1] - pts[0])); ro.append(d[h] / 2 + t)
        r = max(ro)
        s = min((angulo(a, b) for a, b in itertools.combinations(dirs, 2)), default=180.0)
        m = math.radians(max(s, 8.0)) / 2
        L = max(2.0 * r, r / math.tan(m) * 1.1 + 0.8 * r) if self.compacto else max(2.6 * r, r / math.sin(m) * 1.1 + 0.6 * r)
        return min(L, 5.5 * r), s, dirs

    def bulto(self, r, t, techo):
        """Hasta dónde llega el material alrededor de un eje: a los lados y hacia abajo, y hacia arriba (con techo a dos aguas, más)."""
        return r + t, (r + t) / math.cos(math.radians(self.amin)) if techo else r + t

    def perdidas(self, red, E, d, q=None, zcal=None):
        """Pérdida de presión total de cada tramo (Pa), con el reparto q."""
        q = red.q if q is None else q
        out = np.zeros(len(d))
        for k, (o, dest) in enumerate(red.tramos):
            pts, R, _ = E[k]
            L = sum(_norma(b - a) for a, b in zip(pts[:-1], pts[1:]))
            v = abs(q[k]) / (math.pi * (d[k] / 1000) ** 2 / 4)
            pd = self.rho * v * v / 2
            z = 0.0
            dirs = [_u(b - a) for a, b in zip(pts[:-1], pts[1:])]
            for a, b in zip(dirs[:-1], dirs[1:]):
                g = angulo(a, b)
                if g > 1:
                    z += self.codo_vivo(g) if self.codo_vivo else fis.zeta_codo(g, R / d[k])
            pn = 0.0
            if o is not None:
                j = red.padres[o]
                p = E[j][0]
                pn = fis.perdida_nudo(abs(q[j]) / (math.pi * (d[j] / 1000) ** 2 / 4), v, angulo(_u(p[-1] - p[-2]), dirs[0]), self.rho, zcal[k] if zcal is not None else 0.0)
            elif zcal is not None:
                z += zcal[k]
            for b, sale in ((self.bocas[0], False), (self.bocas[1 + dest[1]], True)) if o is None and dest[0] == "s" else \
                    (((self.bocas[0], False),) if o is None else ((self.bocas[1 + dest[1]], True),) if dest[0] == "s" else ()):
                s = (d[k] / b["d_taladro"]) ** 2
                z += (0.35 * (1 - s) ** 2 + s * s if sale else 0.1 * (1 - s))     # cono de 45° y, al salir, la energía cinética que se pierde
            f = fis.perdida_rozamiento(max(abs(q[k]), 1e-12), d[k], L, self.rho, self.mu, self.ks)
            out[k] = (f * self.f_roz + z * pd + pn) * (1 if q[k] >= 0 else -1)
        return out

    def masa(self, red, E, d):
        """Masa aproximada (g) de tubos, almas y apoyos."""
        v = 0.0
        w = self.p["espesor_alma"]
        for k in range(len(d)):
            pts, _, t = E[k]
            r, ro = d[k] / 2, d[k] / 2 + t
            for a, b in zip(pts[:-1], pts[1:]):
                L = _norma(b - a)
                v += math.pi * (ro * ro - r * r) * L
                if L > 1e-6 and inclinacion((b - a) / L) < self.amin - 0.5:
                    h = max(0.0, (a[2] + b[2]) / 2 - 1.41 * ro)
                    v += L * (0.45 * ro * ro + w * (h if h < 20 else 20 + 0.5 * (h - 20)))      # las almas altas van aligeradas
        return v * self.material["rho"] / 1000

    def exceso_areas(self, red, d):
        """Cuánto pasa de su límite la relación de áreas de cada bifurcación. En laminar manda la viscosidad y no hace falta."""
        s = 0.0
        for j in range(red.nudos):
            k = red.padres[j]
            v = red.q[k] / (math.pi * (d[k] / 1000) ** 2 / 4)
            if self.rho * v * d[k] / 1000 / self.mu > 2300:
                s += max(0.0, fis.relacion_areas(d[k], [d[h] for h in red.hijos[j]], self.e["relacion_areas_max"], donde=f"nudo {j}") - self.e["relacion_areas_max"])
        return s

    def castigo(self, red, E, d, motivos=None):
        """Suma de incumplimientos geométricos (mm). Cero = trazado posible. En motivos (dict) va lo que aporta cada causa."""
        c = 0.0

        def causa(que, v):
            if motivos is not None and v > 0:
                motivos[que] = motivos.get(que, 0.0) + float(v)
            return v
        lo, hi = self.caja

        def sale(p, lado, arriba):
            nonlocal c
            c += causa("se sale del espacio disponible", float(np.maximum(lo + lado - p, 0).sum() + np.maximum(p + np.array([lado, lado, arriba]) - hi, 0).sum()))
        segs = []                                            # (a, b, radio exterior, tramo)
        ro = [d[k] / 2 + E[k][2] for k in range(len(d))]
        zonas = [self.zona_nudo(red, E, d, j) for j in range(red.nudos)]
        for j, (L, s, dirs) in enumerate(zonas):
            rj = max(d[k] for k in [red.padres[j]] + red.hijos[j]) / 2
            c += causa("nudo demasiado cerca de la placa", max(0.0, self.alto_nudo(rj) - E[red.padres[j]][0][-1][2]))
            c += causa("ramas demasiado juntas en un nudo", max(0.0, 40.0 - s) * 0.6)
            for e in dirs:                                   # ramas que salen casi tumbadas y no lo están
                i = inclinacion(e)
                if 0.5 < i < self.amin - 0.5:
                    c += causa("ramas que necesitarían soporte", 20)
            # el nudo se ensancha al fundir sus ramas y, si es grande, lleva un techo cónico (ver Constructor.nudo y nudos.bola)
            lado = self.alto_nudo(rj)
            sale(E[red.padres[j]][0][-1], lado, 1.6 * (1.08 * rj + 1.05 * self.pared(2 * rj, 1.5)) if 2.16 * rj > self.p["d_circular_max"] else lado)
        for k, (o, dest) in enumerate(red.tramos):
            pts, R, t = E[k]
            m = len(pts) - 1
            dirs = [_u(b - a) for a, b in zip(pts[:-1], pts[1:])]
            tang = [0.0] + [R * math.tan(math.radians(angulo(a, b)) / 2) for a, b in zip(dirs[:-1], dirs[1:])] + [0.0]
            # a una boca se llega en su dirección; al revés sería un giro de 180° dentro de la rosca
            if o is None:
                c += causa("la entrada queda al revés", 30 * max(0.0, 0.99 + float(dirs[0] @ np.asarray(self.bocas[0]["dir"], float))))
            if dest[0] == "s":
                c += causa(f"no hay sitio para llegar a {self.bocas[1 + dest[1]]['nombre']}", 30 * max(0.0, 0.99 - float(dirs[-1] @ np.asarray(self.bocas[1 + dest[1]]["dir"], float))))
            for a, b in zip(dirs[:-1], dirs[1:]):
                if angulo(a, b) > 95:
                    c += causa("codos de más de 95°", angulo(a, b) - 95)
            if o is not None:
                tang[0] = zonas[o][0]
            if dest[0] == "n":
                tang[-1] = zonas[dest[1]][0]
            for i in range(m):
                L = _norma(pts[i + 1] - pts[i])
                minimo = self.recto(d[k]) if m > 1 and abs(dirs[i][2]) > 0.999 else 0.5
                c += causa("no hay longitud para codos y nudos", max(0.0, tang[i] + tang[i + 1] + minimo - L - 1e-6))
                segs.append((pts[i], pts[i + 1], ro[k], k))
            # codo fuera de plano entre un trozo tumbado y otro inclinado: no se puede apoyar bien
            for a, b in zip(dirs[:-1], dirs[1:]):
                ia, ib = inclinacion(a), inclinacion(b)
                if min(ia, ib) < 1 and 1 < max(ia, ib) < 89:
                    x, y = (a, b) if ia > ib else (b, a)
                    g = _u(np.array([x[0], x[1], 0.0])) * (1 if x[:2] @ y[:2] > 0 else -1)
                    c += causa("codos inclinados fuera de plano", 0.3 * max(0.0, angulo(g, y) - 0.5))
        for a, b, r, k in segs:
            techo = d[k] > self.p["d_circular_max"] and inclinacion(b - a) < self.amin - 0.5
            for p in (a, b):
                sale(p, *self.bulto(d[k] / 2, r - d[k] / 2, techo))
        # las bases de boca quedan dentro por construcción; lo demás se comprueba arriba. Separación entre tramos:
        fin = [(np.asarray(b["pos"], float), np.asarray(b["pos"], float) - np.asarray(b["dir"], float) * b["prof"], b["d_boca"] / 2) for b in self.bocas]
        vec = {}
        for k, (o, dest) in enumerate(red.tramos):
            vec[k] = {("n", o) if o is not None else ("b", 0), dest if dest[0] == "n" else ("b", 1 + dest[1])}
        pa, pb, pc, pd, pide, quien = [], [], [], [], [], []

        def pareja(a, b, c_, d_, falta, con):
            pa.append(a); pb.append(b); pc.append(c_); pd.append(d_); pide.append(falta); quien.append(con)
        fuera = {}

        def recorte(i, n):
            """Tramo recto i visto desde fuera de la zona orgánica del nudo n."""
            if (i, n) not in fuera:
                fuera[i, n] = _recorta(segs[i][0], segs[i][1], E[red.padres[n]][0][-1], zonas[n][0])
            return fuera[i, n]
        for i in range(len(segs)):
            a, b, r, k = segs[i]
            for jj in range(i + 1, len(segs)):
                a2, b2, r2, k2 = segs[jj]
                if k == k2:
                    continue
                comun = [x for x in vec[k] & vec[k2] if x[0] == "n"]
                if comun:
                    x, y = recorte(i, comun[0][1]), recorte(jj, comun[0][1])
                    if x[0] is not None and y[0] is not None:
                        pareja(*x, *y, r + r2 + 0.6, "tramos que se tocan")
                else:
                    pareja(a, b, a2, b2, r + r2 + 2.0, "tramos que se tocan")
            for m, (p, q, R) in enumerate(fin):
                if ("b", m) not in vec[k]:
                    pareja(a, b, p, q, r + R + 1.5, "choca con " + self.bocas[m]["nombre"])
            e = b - a
            tumbado = abs(e[2]) < math.sin(math.radians(self.amin - 0.5)) * math.sqrt(float(e @ e))
            for ob in self.obst:
                if isinstance(ob, Cilindro):
                    pareja(a, b, ob.a, ob.b, r + 1.5 + ob.r, "choca con " + ob.nombre)
                    if tumbado and ob.eje == 2 and ob.lo < max(a[2], b[2]):
                        pareja(np.array([a[0], a[1], ob.lo]), np.array([b[0], b[1], ob.lo]), ob.a, ob.a, r + 1.5 + ob.r, "choca con " + ob.nombre)
                else:
                    c += causa("choca con " + ob.nombre, max(0.0, r + 1.5 - ob.distancia(a, b, tumbado)))
        if pa:
            falta = np.maximum(np.array(pide) - dist_lote(np.array(pa), np.array(pb), np.array(pc), np.array(pd)), 0)
            c += float(falta.sum())
            if motivos is not None:
                for x, y in zip(falta, quien):
                    causa(y, x)
        return c

    def coste(self, red, N, d, ref):
        E = self.ejes(red, N, d)
        c = self.castigo(red, E, d)
        dp = self.perdidas(red, E, d)
        peor = max(sum(dp[k] for k in red.camino(i)) for i in range(len(self.bocas) - 1))
        spr = np.ptp([sum(dp[k] for k in red.camino(i)) for i in range(len(self.bocas) - 1)])
        m = self.masa(red, E, d)
        w = self.e["pesos"]
        return w["perdida"] * (peor + 0.3 * spr) / ref[0] + w["masa"] * m / ref[1] + (MURO * 0.05 * c if c > 0 else 0.0), c, peor, m


def _recorta(a, b, centro, L):
    """Parte del segmento que queda fuera de la bola del nudo (o nada)."""
    da, db = _norma(a - centro), _norma(b - centro)
    if da >= L and db >= L:
        return a, b
    if da < L and db < L:
        return None, None
    e = _u(b - a)
    if da < L:
        s = -(a - centro) @ e + math.sqrt(max(0.0, ((a - centro) @ e) ** 2 - da * da + L * L))
        return a + e * s, b
    s = -(b - centro) @ (-e) + math.sqrt(max(0.0, ((b - centro) @ e) ** 2 - db * db + L * L))
    return a, b - e * s


# ---------------------------------------------------------------- obstáculos (en el sistema de la placa)

class Cilindro:
    """Cilindro recto paralelo a un eje de la placa, entre dos cotas."""
    def __init__(self, p, eje, r, lo, hi, nombre):
        self.p, self.eje, self.r, self.lo, self.hi, self.nombre = np.asarray(p, float), eje, r, lo, hi, nombre
        self.a, self.b = self.p.copy(), self.p.copy()
        self.a[eje], self.b[eje] = lo, hi

    def distancia(self, a, b, tumbado):
        d = dist_segmentos(a, b, self.a, self.b) - self.r
        if tumbado and self.eje == 2:                        # el alma baja hasta la placa: cuenta en planta
            a2, b2 = a.copy(), b.copy()
            a2[2] = b2[2] = self.lo
            if self.lo < max(a[2], b[2]):
                d = min(d, dist_segmentos(a2, b2, self.a, self.a) - self.r)
        return d


class Caja:
    def __init__(self, lo, hi, nombre):
        self.lo, self.hi, self.nombre = np.asarray(lo, float), np.asarray(hi, float), nombre

    def distancia(self, a, b, tumbado):
        t = np.linspace(0, 1, 9)[:, None]
        P = a + t * (b - a)
        if tumbado:
            P = np.concatenate([P, P * [1, 1, 0], P * [1, 1, 0.5]])
        q = np.maximum(np.maximum(self.lo - P, P - self.hi), 0)
        return float(np.linalg.norm(q, axis=1).min())


# ---------------------------------------------------------------- optimización

def _rejilla(v, imanes, paso=0.5, radio=3.0):
    for m in imanes:
        if abs(v - m) < radio:
            return float(m)
    return round(v / paso) * paso


def _inicio(red, P, lo, hi, r, lim, pop, semilla):
    """Población inicial: al azar en el espacio más algunas colocaciones razonables (nudo bajo sus salidas, cerca de la placa)."""
    rng = np.random.default_rng(semilla)
    a, b = np.array(lim).T
    X = a + rng.random((pop * len(lim), len(lim))) * (b - a)

    def hojas(k):
        o, d = red.tramos[k]
        return [d[1]] if d[0] == "s" else [i for h in red.hijos[d[1]] for i in hojas(h)]
    i = 0
    for f in (1.0, 0.7, 0.4):                                # 1 = bajo el centro de sus salidas; menos = hacia la entrada
        for z in (r, P[0, 2], 0.5 * (lo[2] + hi[2]), hi[2] - r):
            if i >= len(X) // 2:
                break
            N = []
            for j in range(red.nudos):
                c = P[1:][hojas(red.padres[j])].mean(0)
                q = P[0] + f * (c - P[0])
                N += [q[0], q[1], z]
            N += list(a[len(N):] + (b - a)[len(N):] * (0.0, 0.35, 0.7)[i % 3])
            X[i] = np.clip(N, a, b)
            i += 1
    return X


def colocar(pr, red, semilla=1, rapido=False):
    """Posiciones de los nudos que minimizan pérdida y masa con las normas de fabricación."""
    d = np.array([min(max(fis.diametro_por_velocidad(red.q[k], 0.6 * pr.e["velocidad_max"]), pr.limites_d(red, k)[0]), pr.limites_d(red, k)[1]) for k in range(len(red.tramos))])
    lo, hi = pr.caja
    libres = pr.grupos_libres()
    if red.nudos == 0 and not libres:
        E = pr.ejes(red, np.zeros((0, 3)), d)
        return np.zeros((0, 3)), d, pr.castigo(red, E, d), []
    r = d.max() / 2 + pr.pared(d.max())
    P = np.array([b["pos"] for b in pr.bocas], float)
    imx = sorted(set(P[:, 0].tolist()) | {float(a + b) / 2 for a, b in itertools.combinations(sorted(set(P[1:, 0].tolist())), 2)})
    imy = sorted(set(P[:, 1].tolist()) | {float(a + b) / 2 for a, b in itertools.combinations(sorted(set(P[1:, 1].tolist())), 2)})
    imz = sorted({float(b["pos"][2]) for b in pr.bocas if abs(b["dir"][2]) < 0.5} | {float(math.ceil(2 * pr.alto_nudo(d.max() / 2)) / 2)})

    nz = len(libres)

    def descifra(x):
        zs = [round(float(z) * 2) / 2 for z in x[len(x) - nz:]] if nz else []
        for i, g in enumerate(libres):                       # si puede ir a la altura de otra boca, mejor alineada
            for q in [float(b["pos"][2]) for j, b in enumerate(pr.bocas) if j not in g and abs(b["dir"][2]) < 0.5]:
                if abs(zs[i] - q) < 4.0:
                    zs[i] = q
            pr.fijar_alturas(zs[: i + 1])
        N = x[: len(x) - nz].reshape(-1, 3).copy()
        imz_ = sorted(set(imz) | {float(b["pos"][2]) for b in pr.bocas if abs(b["dir"][2]) < 0.5})
        for j in range(red.nudos):
            o = red.tramos[red.padres[j]][0]
            ref = N[o] if o is not None else None
            N[j, 0] = _rejilla(N[j, 0], imx)
            N[j, 1] = _rejilla(N[j, 1], ([ref[1]] if ref is not None else []) + imy)
            N[j, 2] = _rejilla(N[j, 2], ([ref[2]] if ref is not None else []) + imz_, radio=4.0)
        return N
    # referencias de pérdida y masa: las de un tubo recto de la entrada al centro de las salidas
    Lr = float(np.linalg.norm(P[1:].mean(0) - P[0])) + 1
    q0 = red.q.max()
    ref = (fis.perdida_rozamiento(q0, d[0], Lr, pr.rho, pr.mu, pr.ks) + 1.5 * pr.rho * (q0 / (math.pi * (d[0] / 1000) ** 2 / 4)) ** 2 / 2,
           math.pi * ((d[0] / 2 + pr.pared(d[0])) ** 2 - d[0] ** 2 / 4) * Lr * 2 * pr.material["rho"] / 1000)

    def f(x):
        return pr.coste(red, descifra(x), d, ref)[0]
    lim = [(lo[i] + r, hi[i] - r) for _ in range(red.nudos) for i in range(3)]
    lim += [(pr.bocas[g[0]]["d_boca"] / 2 + 2.0, hi[2] - pr.bocas[g[0]]["d_boca"] / 2) for g in libres]
    n = len(lim)
    res = differential_evolution(f, lim, popsize=max(5, 60 // n) if rapido else max(7, 100 // n), maxiter=25 if rapido else 70, tol=1e-4,
                                 seed=semilla, polish=False, init=_inicio(red, P, lo, hi, r, lim, max(5, 60 // n) if rapido else max(7, 100 // n), semilla), mutation=(0.4, 0.9), recombination=0.8)
    x = res.x
    r2 = minimize(f, x, method="Nelder-Mead", options={"maxfev": 60 * n, "initial_simplex": np.vstack([x] + [x + 4.0 * np.eye(n)[i] for i in range(n)])})
    if r2.fun < res.fun:
        x = r2.x
    N = descifra(x)
    J, c, peor, m = pr.coste(red, N, d, ref)
    return N, d, c, [float(pr.bocas[g[0]]["pos"][2]) for g in libres]


def reparto(pr, red, E, d, zcal=None):
    """Caudal real de cada salida si todas descargan a la misma presión, y pérdida de entrada a salida (Pa)."""
    ns = len(pr.bocas) - 1
    if ns == 1:
        return np.array([1.0]), float(pr.perdidas(red, E, d, None, zcal).sum())
    cam = [red.camino(i) for i in range(ns)]
    x = pr.q / pr.q.sum()
    Q = pr.q.sum()

    def caudales(x):
        q = np.zeros(len(d))
        for i, c in enumerate(cam):
            q[c] += x[i] * Q
        return q

    def res(x):
        dp = pr.perdidas(red, E, d, caudales(x), zcal)
        return np.array([dp[c].sum() for c in cam])
    # punto fijo amortiguado: caudal ∝ (pérdida común / pérdida propia)^½
    for _ in range(80):
        p = res(x)
        pm = float((p * x).sum())
        nx = x * np.sqrt(np.maximum(pm, 1e-12) / np.maximum(p, 1e-12))
        nx /= nx.sum()
        if np.abs(nx - x).max() < 1e-6:
            x = nx
            break
        x = 0.4 * x + 0.6 * nx
    return x, float(res(x).mean())


def equilibrar(pr, red, N, d0, zcal=None, cerca=0.0):
    """Diámetros que reparten el caudal como se pide, con la menor pérdida y masa. cerca: cuánto cuesta alejarse de d0; en el bucle,
    los coeficientes medidos solo valen cerca de la geometría en la que se midieron."""
    ns = len(pr.bocas) - 1
    lim = [pr.limites_d(red, k) for k in range(len(d0))]
    cam = [red.camino(i) for i in range(ns)]
    E0 = pr.ejes(red, N, d0)
    p0 = max(pr.perdidas(red, E0, d0, None, zcal)[c].sum() for c in cam)
    m0 = pr.masa(red, E0, d0)
    w = pr.e["pesos"]
    pmax, d_ref = pr.e["perdida_max_bar"], np.asarray(d0, float)

    def f(d):
        E = pr.ejes(red, N, d)
        dp = pr.perdidas(red, E, d, None, zcal)
        p = np.array([dp[c].sum() for c in cam])
        c = pr.castigo(red, E, d)
        J = w["perdida"] * p.max() / p0 + w["masa"] * pr.masa(red, E, d) / m0 + 30 * (np.ptp(p) / max(p.max(), 1e-9)) ** 2 + 2.0 * c
        J += 10 * pr.exceso_areas(red, d) + cerca * float((np.log(d / d_ref) ** 2).sum())
        if pmax:
            J += 20 * max(0.0, p.max() / 1e5 / pmax - 1)
        return J
    d = np.clip(d0, [a for a, _ in lim], [b for _, b in lim])
    mejor = (f(d), d)
    for s in (1.0, 0.85, 1.15):
        x0 = np.clip(d * s, [a for a, _ in lim], [b for _, b in lim])
        r = minimize(f, x0, method="Powell", bounds=lim, options={"maxiter": 12, "xtol": 5e-3, "ftol": 1e-5})
        if r.fun < mejor[0]:
            mejor = (r.fun, r.x)
    d = np.clip(np.round(mejor[1] / 0.05) * 0.05, [a for a, _ in lim], [b for _, b in lim])
    return d


def limitados(pr, red, d):
    """Tramos cuyo diámetro ya no puede crecer o menguar, con la causa. Para explicar un reparto que no se alcanza."""
    out = []
    for k in range(len(d)):
        a, b = pr.limites_d(red, k)
        if d[k] <= a + 0.051:
            out.append(f"tramo {k} no puede ser más fino ({d[k]:.1f} mm: velocidad máxima o canal mínimo)")
        elif d[k] >= b - 0.051:
            out.append(f"tramo {k} no puede ser más ancho ({d[k]:.1f} mm: lo limita su boca)")
    return out


def _candidato(a):
    pr, nombre, arbol, semilla, rapido = a
    red = Red(arbol, pr.bocas, pr.q)
    N, d, c, zs = colocar(pr, red, semilla, rapido)
    d = equilibrar(pr, red, N, d)
    return {"nombre": nombre, "alturas": zs, "red": red, "N": N, "d": d, **evaluar(pr, red, N, d)}


def evaluar(pr, red, N, d, zcal=None):
    E = pr.ejes(red, N, d)
    x, dp = reparto(pr, red, E, d, zcal)
    return dict(castigo=pr.castigo(red, E, d), reparto=x, perdida=dp, masa=pr.masa(red, E, d),
                desequilibrio=float(np.abs(x / (pr.q / pr.q.sum()) - 1).max() * 100))


def resolver(pr, semilla=1, rapido=False, solo=None):
    """Prueba todas las topologías y devuelve los candidatos, mejor primero."""
    n = len(pr.bocas) - 1
    tareas = [(pr, nombre, arbol, semilla, rapido) for nombre, arbol in topologias(n, pr.orden).items() if not solo or nombre == solo]
    out = None
    if len(tareas) > 1:
        try:
            # «spawn»: OpenCascade y MKL ya tienen hilos en marcha y una copia del proceso (fork) podría quedarse bloqueada
            with ProcessPoolExecutor(min(len(tareas), os.cpu_count() or 1), mp_context=multiprocessing.get_context("spawn")) as ex:
                out = list(ex.map(_candidato, tareas))
        except (OSError, BrokenProcessPool, ImportError):
            out = None                       # sin procesos auxiliares: uno detrás de otro, mismo resultado
    if out is None:
        out = [_candidato(a) for a in tareas]
    p0, m0 = min(o["perdida"] for o in out), min(o["masa"] for o in out)
    w = pr.e["pesos"]
    for o in out:
        o["nota"] = w["perdida"] * o["perdida"] / p0 + w["masa"] * o["masa"] / m0 + 0.05 * max(0.0, o["desequilibrio"] - pr.e["reparto_tol_pct"]) + 5 * o["castigo"]
    out.sort(key=lambda o: o["nota"])
    pr.fijar_alturas(out[0]["alturas"])
    return out
