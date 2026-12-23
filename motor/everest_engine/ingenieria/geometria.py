"""Geometría del manifold: tubos, codos, bocas, almas y base son B-rep exacto; solo los nudos salen del implícito."""
import math

import numpy as np
from OCP.BRepBuilderAPI import BRepBuilderAPI_MakeEdge, BRepBuilderAPI_MakeFace, BRepBuilderAPI_MakeVertex, BRepBuilderAPI_MakeWire
from OCP.BRepOffsetAPI import BRepOffsetAPI_ThruSections
from OCP.BRepPrimAPI import BRepPrimAPI_MakeBox, BRepPrimAPI_MakeCone, BRepPrimAPI_MakeCylinder, BRepPrimAPI_MakePrism, BRepPrimAPI_MakeRevol
from OCP.gp import gp_Ax1, gp_Ax2, gp_Circ, gp_Dir, gp_Pnt, gp_Vec
from OCP.GC import GC_MakeArcOfCircle

from . import fabricacion as fab
from . import nudos
from .trazado import _norma, _u, angulo, inclinacion
from .union import Pieza

Z = np.array([0.0, 0.0, 1.0])


def P(p):
    return gp_Pnt(float(p[0]), float(p[1]), float(p[2]))


def D(v):
    return gp_Dir(float(v[0]), float(v[1]), float(v[2]))


def V(v):
    return gp_Vec(float(v[0]), float(v[1]), float(v[2]))


class Marco:
    """Plano de una sección: origen, lado (x), arriba (y) y avance (z)."""
    def __init__(self, o, e, arriba=None):
        self.o, self.e = np.asarray(o, float), _u(np.asarray(e, float))
        up = np.asarray(arriba if arriba is not None else Z, float)
        up = up - (up @ self.e) * self.e
        if _norma(up) < 1e-6:
            up = np.array([1.0, 0, 0]) - self.e[0] * self.e
        self.y = _u(up)
        self.x = np.cross(self.y, self.e)

    def en(self, o):
        return Marco(o, self.e, self.y)

    def p(self, x, y):
        return self.o + x * self.x + y * self.y


def contorno(m, r, techo=False, cuna=False, alto=None, alma=0.0, ang=45.0):
    """Alambre de la sección. Círculo; con «techo», gota hacia arriba; con «cuna», gota invertida por debajo; con «alto»,
    además un alma de grosor «alma» que baja hasta la placa (a «alto» mm por debajo del eje)."""
    f = math.radians(90 - ang)
    c, s, tg = r * math.cos(f), r * math.sin(f), math.tan(math.radians(ang))
    if not techo and not cuna:
        w = BRepBuilderAPI_MakeWire(BRepBuilderAPI_MakeEdge(gp_Circ(gp_Ax2(P(m.o), D(m.e), D(m.x)), r)).Edge())
        return w.Wire()
    aristas = []

    def recta(a, b):
        if math.hypot(a[0] - b[0], a[1] - b[1]) > 1e-7:
            aristas.append(BRepBuilderAPI_MakeEdge(P(m.p(*a)), P(m.p(*b))).Edge())

    def arco(a, b, g):
        q = GC_MakeArcOfCircle(P(m.p(*a)), P(m.p(r * math.cos(g), r * math.sin(g))), P(m.p(*b))).Value()
        aristas.append(BRepBuilderAPI_MakeEdge(q).Edge())
    der_ini = (c, -s) if cuna else (0.0, -r)
    arriba = (c, s) if techo else (0.0, r)
    arco(der_ini, arriba, 0.0)
    if techo:
        recta((c, s), (0.0, r / math.cos(math.radians(ang))))
        recta((0.0, r / math.cos(math.radians(ang))), (-c, s))
    arco((-arriba[0], arriba[1]), (-der_ini[0], der_ini[1]), math.pi)
    if cuna:
        pico = r / math.cos(math.radians(ang))
        if alto is None or alma <= 0:
            pts = [(-c, -s), (0.0, -pico), (c, -s)]
        else:
            h2 = alma / 2
            y1 = -s - (c - h2) * tg
            if -alto >= y1:                                  # la placa llega antes que el alma: pie ancho
                x = c - (alto - s) / tg
                pts = [(-c, -s), (-x, -alto), (x, -alto), (c, -s)]
            else:
                pts = [(-c, -s), (-h2, y1), (-h2, -alto), (h2, -alto), (h2, y1), (c, -s)]
        for a, b in zip(pts[:-1], pts[1:]):
            recta(a, b)
    w = BRepBuilderAPI_MakeWire()
    for a in aristas:
        w.Add(a)
    if not w.IsDone():
        raise ValueError("Sección de tramo no válida")
    return w.Wire()


def cara(w):
    return BRepBuilderAPI_MakeFace(w, True).Face()


def recto(w, v):
    return BRepPrimAPI_MakePrism(cara(w), V(v)).Shape()


def girado(w, centro, eje, grados):
    return BRepPrimAPI_MakeRevol(cara(w), gp_Ax1(P(centro), D(eje)), math.radians(grados)).Shape()


def reglado(w1, w2):
    t = BRepOffsetAPI_ThruSections(True, True)
    t.AddWire(w1)
    t.AddWire(w2)
    t.CheckCompatibility(False)
    t.Build()
    return t.Shape()


def reglado_gota(m1, r1, gota1, m2, r2, gota2, ang=45.0):
    """Transición reglada entre dos secciones con las mismas cuatro aristas, cada una en gota o redonda."""
    def alambre(m, r, gota):
        f = math.radians(90 - ang)
        a = BRepBuilderAPI_MakeWire()
        en = lambda g: P(m.p(r * math.cos(g), r * math.sin(g)))
        arco = lambda g0, g1: BRepBuilderAPI_MakeEdge(GC_MakeArcOfCircle(en(g0), en((g0 + g1) / 2), en(g1)).Value()).Edge()
        a.Add(arco(-math.pi / 2, f))
        if gota:
            cumbre = P(m.p(0.0, r / math.cos(math.radians(ang))))
            a.Add(BRepBuilderAPI_MakeEdge(en(f), cumbre).Edge())
            a.Add(BRepBuilderAPI_MakeEdge(cumbre, en(math.pi - f)).Edge())
        else:
            a.Add(arco(f, math.pi / 2))
            a.Add(arco(math.pi / 2, math.pi - f))
        a.Add(arco(math.pi - f, 1.5 * math.pi))
        return a.Wire()
    return reglado(alambre(m1, r1, gota1), alambre(m2, r2, gota2))


def cilindro(p, e, r, L):
    return BRepPrimAPI_MakeCylinder(gp_Ax2(P(p), D(e)), r, L).Shape()


def cono(p, e, r1, r2, L):
    return cilindro(p, e, r1, L) if abs(r1 - r2) < 1e-6 else BRepPrimAPI_MakeCone(gp_Ax2(P(p), D(e)), r1, r2, L).Shape()


def prisma(pts, v):
    w = BRepBuilderAPI_MakeWire()
    for a, b in zip(pts, pts[1:] + pts[:1]):
        w.Add(BRepBuilderAPI_MakeEdge(P(a), P(b)).Edge())
    return recto(w.Wire(), v)


# ---------------------------------------------------------------- un tramo = rectas y codos

def trozos(pts, R):
    """Descompone la polilínea en rectas y arcos tangentes."""
    dirs = [_u(b - a) for a, b in zip(pts[:-1], pts[1:])]
    out, ini = [], pts[0]
    for i in range(1, len(pts) - 1):
        a, b = dirs[i - 1], dirs[i]
        g = angulo(a, b)
        if g < 0.05:
            continue
        t = R * math.tan(math.radians(g) / 2)
        q1, q2 = pts[i] - a * t, pts[i] + b * t
        n = _u(np.cross(a, b))
        out.append(("recta", ini, q1, a))
        out.append(("codo", q1, q2, a, b, q1 + np.cross(n, a) * R, n, g))
        ini = q2
    out.append(("recta", ini, pts[-1], dirs[-1]))
    return out


class Constructor:
    """Junta las piezas de fuera y de dentro. z = 0 es la placa."""

    def __init__(self, perfil, finura=0.8, tolerancia=0.04, nudos_con=None):
        self.p = perfil
        self.ext, self.int = [], []
        self.ang = perfil.get("angulo_min", 45.0)
        self.alma = perfil.get("espesor_alma", 3.0)
        self.finura, self.tol = finura, tolerancia         # lado del parche / radio de la rama más fina
        self.pendientes, self.huecos = [], []
        self.zocalo = 5.0                                    # alto de la franja que queda bajo las ventanas del alma
        self.nudos_con = nudos_con                           # constructor alternativo (Rhino)
        self.fichas = []

    def fuera(self, forma, nombre):
        self.ext.append(Pieza(forma, nombre))

    def dentro(self, forma, nombre):
        self.int.append(Pieza(forma, nombre))

    def tramo(self, k, pts, R, r, t, gota, ini=0.0, fin=0.0, hueco=0.0):
        """Tramo k. ini, fin: lo que se recorta en cada extremo porque ahí empieza un nudo orgánico."""
        nom_e, nom_i = f"Exterior tramo {k}", f"Canal tramo {k}"
        ro = r + t
        ts = trozos(pts, R)
        for i, tr in enumerate(ts):
            if tr[0] == "recta":
                _, a, b, e = tr
                a = a + e * ini if i == 0 else a
                b = b - e * fin if i == len(ts) - 1 else b
                if (b - a) @ e < 1e-6:
                    continue
                if gota and abs(e[2]) > 0.999 and len(ts) > 1:
                    self._vertical(ts, i, a, b, e, r, ro, nom_e, nom_i)
                    continue
                m = Marco(a, e)
                tumbado = inclinacion(e) < self.ang - 0.5
                if tumbado:
                    w = contorno(m, ro, gota, True, a[2], self.alma, self.ang)
                else:
                    w = contorno(m, ro, gota, False, ang=self.ang)
                self.fuera(recto(w, b - a), nom_e)
                if tumbado:
                    self._ventanas(k, a, b, e, ro)
                self.dentro(recto(contorno(m, r, gota, ang=self.ang), b - a), nom_i)
            else:
                _, a, b, ea, eb, c, n, g = tr
                ia, ib = inclinacion(ea), inclinacion(eb)
                # la sección se dibuja en el extremo más tumbado, donde «arriba» está claro
                if ia <= ib:
                    m, eje = Marco(a, ea), n
                else:
                    m, eje = Marco(b, eb), -n
                self.dentro(girado(contorno(m, r, gota, ang=self.ang), c, eje, g), nom_i)
                plano = abs(n[2]) > 0.999                    # codo en planta: el alma gira con él
                if plano:
                    self.fuera(girado(contorno(m, ro, gota, True, a[2], self.alma, self.ang), c, eje, g), nom_e)
                    continue
                tumbado = min(ia, ib) < self.ang - 0.5
                self.fuera(girado(contorno(m, ro, gota, tumbado, ang=self.ang), c, eje, g), nom_e)
                if tumbado and abs(n[2]) < 1e-3:
                    self._alma_codo(m, c, eje, g, R, nom_e)
                    self._quilla(b if ia <= ib else a, eb if ia <= ib else -ea, ro, nom_e)
        return ro

    def _vertical(self, ts, i, a, b, e, r, ro, nom_e, nom_i):
        """Recta vertical de un tramo en gota: ya no necesita techo, así que pasa a redonda nada más dejar el codo."""
        codos = [ts[j] for j in (i - 1, i + 1) if 0 <= j < len(ts)]
        L = _norma(b - a)
        l = min(1.6 * r, 0.9 * L / len(codos))
        for t in codos:
            _, qa, qb, ea, eb, _, _, _ = t
            antes = i > 0 and t is ts[i - 1]
            o, av, tum = (qb, e, ea) if antes else (qa, -e, eb)
            m = Marco(o, av, -tum * np.sign(e[2]))           # la cumbre de la gota, girada con el codo, queda hacia el tramo tumbado
            self.fuera(reglado_gota(m, ro, True, m.en(o + av * l), ro, False, self.ang), nom_e)
            self.dentro(reglado_gota(m, r, True, m.en(o + av * l), r, False, self.ang), nom_i)
            if antes:
                a = a + e * l
            else:
                b = b - e * l
        self.fuera(cilindro(a, e, ro, _norma(b - a)), nom_e)
        self.dentro(cilindro(a, e, r, _norma(b - a)), nom_i)

    def _ventanas(self, k, a, b, e, ro):
        """Aligera las almas altas con huecos de techo a dos aguas, que se imprimen sin soporte."""
        poste, zocalo = 2.0 * self.alma, self.zocalo
        L = _norma(b - a)
        alto = a[2] - ro / math.cos(math.radians(self.ang)) - self.alma - zocalo
        if L < 3.0 * poste or alto < 12.0:
            return
        m = max(1, math.ceil((L - poste) / (1.1 * alto + poste)))
        w = (L - (m + 1) * poste) / m
        tg = math.tan(math.radians(self.ang))
        if w < 6.0:
            return
        lado = _u(np.cross(Z, e)) * (self.alma + 4.0)
        for i in range(m):
            o = np.array([a[0], a[1], 0.0]) + e * (poste + i * (w + poste)) - lado / 2
            recta = alto - w / 2 * tg
            r = min(2.5, w / 5)
            z = lambda s, h: o + e * s + Z * (zocalo + h)
            if recta < r + 1:
                pts = [z(0, 0), z(w, 0), z(w / 2, min(w / 2 * tg, alto))]
            else:                                            # esquinas de abajo en chaflán
                pts = [z(r, 0), z(w - r, 0), z(w, r), z(w, recta), z(w / 2, alto), z(0, recta), z(0, r)]
            self.huecos.append((k, o + lado / 2, e, w, zocalo, zocalo + alto, _norma(lado) / 2, Pieza(prisma(pts, lado), "Exterior ventana")))

    def ventanas_libres(self, E, d, esp):
        """Las ventanas que no se acercan a ningún otro tramo: una ventana no puede morder la pared de un canal que pasa por delante."""
        libres = []
        for k, o, e, w, z0, z1, medio, pieza in self.huecos:
            n = np.cross(Z, e)
            choca = False
            for j, (pts, *_) in enumerate(E):
                if j == k:
                    continue
                r = (d[j] / 2 + esp[j]) / math.cos(math.radians(self.ang)) + self.alma / 2
                for a, b in zip(pts[:-1], pts[1:]):
                    X = np.linspace(a, b, max(2, int(_norma(np.subtract(b, a))) + 1)) - o
                    q = np.stack([X @ e, X @ n, X[:, 2]], 1)
                    q -= np.clip(q, [0, -medio, z0], [w, medio, z1])
                    choca |= bool(np.linalg.norm(q, axis=1).min() < r)
            if not choca:
                libres.append(pieza)
        return libres

    def _quilla(self, o, e, ro, nombre):
        """Remate de la gota invertida al acabar el codo: se afila hasta desaparecer en el tubo, siempre por encima del ángulo mínimo."""
        if abs(e[2]) > 0.999:
            return
        m = Marco(o, e)
        f = math.radians(90 - self.ang)
        c, s, pico = ro * math.cos(f), ro * math.sin(f), ro / math.cos(math.radians(self.ang))
        t = BRepOffsetAPI_ThruSections(True, True)
        w = BRepBuilderAPI_MakeWire()
        q = [m.p(-c, -s), m.p(0, -pico), m.p(c, -s)]
        for a, b in zip(q, q[1:] + q[:1]):
            w.Add(BRepBuilderAPI_MakeEdge(P(a), P(b)).Edge())
        t.AddWire(w.Wire())
        t.AddVertex(BRepBuilderAPI_MakeVertex(P(m.p(0, -0.97 * ro) + m.e * 3.0 * (pico - ro))).Vertex())
        t.Build()
        self.fuera(t.Shape(), nombre)

    def _alma_codo(self, m, c, eje, g, R, nombre):
        """Alma vertical bajo la parte del codo que está a menos del ángulo mínimo."""
        # avance desde el extremo tumbado hasta que la tangente llega al ángulo mínimo
        pasos = [min(g, self.ang) * i / 16 for i in range(17)]
        rad = m.o - c
        pts = []
        for x in pasos:
            q = math.radians(x)
            pts.append(c + rad * math.cos(q) + np.cross(eje, rad) * math.sin(q))
        a, h, b = pts[0], pts[len(pts) // 2], pts[-1]
        w = BRepBuilderAPI_MakeWire()
        w.Add(BRepBuilderAPI_MakeEdge(GC_MakeArcOfCircle(P(a), P(h), P(b)).Value()).Edge())
        a0, b0 = np.array([a[0], a[1], 0.0]), np.array([b[0], b[1], 0.0])
        for x, y in ((b, b0), (b0, a0), (a0, a)):
            w.Add(BRepBuilderAPI_MakeEdge(P(x), P(y)).Edge())
        lado = _u(np.cross(Z, _u(b0 - a0))) * self.alma
        f = BRepBuilderAPI_MakeFace(w.Wire(), True).Face()
        from .union import Pieza as _P                       # el prisma se centra en el plano del codo
        from OCP.BRepBuilderAPI import BRepBuilderAPI_Transform
        from OCP.gp import gp_Trsf
        tr = gp_Trsf()
        tr.SetTranslation(V(-lado / 2))
        f = BRepBuilderAPI_Transform(f, tr, True).Shape()
        self.ext.append(_P(BRepPrimAPI_MakePrism(f, V(lado)).Shape(), nombre))

    def boca(self, b, r, t, gota, largo_cono):
        """Boca con su rosca: por fuera, cilindro (o perfil apoyado en la placa) y transición de 45°; por dentro, piloto."""
        n = np.asarray(b["dir"], float)
        pos = np.asarray(b["pos"], float)
        e = -n
        R, ro, prof = b["d_boca"] / 2, r + t, b["prof"]
        fondo, base = pos + e * prof, pos + e * (prof + largo_cono)
        nom = b["nombre"]
        horizontal = abs(n[2]) < 0.5
        s = self.p.get("sobrematerial", 0.0)
        dp = fab.taladro_piloto(b["d_taladro"], s, horizontal, self.ang, donde=nom)
        rp = max(dp / 2, r)
        g_piloto = horizontal and (gota or 2 * rp > self.p.get("d_circular_max", 8.0))
        if horizontal:
            m1, m2 = Marco(pos, e), Marco(base, e)
            h = pos[2]
            self.fuera(recto(contorno(m1, R, False, True, h, self.alma, self.ang), e * prof), f"Exterior {nom}")
            mf = m1.en(fondo)
            # mismas aristas en las dos secciones: la transición es reglada
            self.fuera(self._apoyado(mf, m2, R, ro, h), f"Exterior {nom}")
            if g_piloto or gota:
                self.dentro(reglado_gota(mf, rp, g_piloto or gota, m2, r, gota, self.ang), f"Canal {nom}")
                # el techo del canal asoma por encima del cono de la boca: lo cubre otro igual, una pared más ancho
                self.fuera(reglado_gota(mf, rp + t, True, m2, ro, gota, self.ang), f"Exterior {nom}")
            else:
                self.dentro(cono(mf.o, mf.e, rp, r, _norma(m2.o - mf.o)), f"Canal {nom}")
        else:
            self.fuera(cilindro(pos, e, R, prof), f"Exterior {nom}")
            self.fuera(cono(fondo, e, R, ro, largo_cono), f"Exterior {nom}")
            self.dentro(cono(fondo, e, rp, r, largo_cono), f"Canal {nom}")
        # piloto (lo que se imprime) y taladro final con su punta de 118° (lo que se mecaniza)
        m = Marco(pos + n * 5.0, e)
        piloto = recto(contorno(m, rp, g_piloto, ang=self.ang), e * (prof + 5.0))
        rt = b["d_taladro"] / 2
        broca = [Pieza(cilindro(pos + n * 5.0, e, rt, prof + 5.0), f"Rosca {nom} {b['rosca']}"),
                 Pieza(cono(fondo, e, rt, 0.0, rt / math.tan(math.radians(59))), f"Rosca {nom} {b['rosca']}")]
        tapa = None
        if s > 0:
            w = contorno(Marco(pos + n * s, e), R, False, horizontal, pos[2] if horizontal else None, self.alma, self.ang)
            tapa = Pieza(recto(w, e * (s + 0.01)), f"Cara {nom}")
        return {"nombre": nom, "d_piloto": 2 * rp, "piloto": Pieza(piloto, f"Canal {nom}"), "broca": broca, "tapa": tapa}

    def _apoyado(self, m1, m2, R, ro, h):
        """Transición de la boca al tramo, las dos apoyadas en la placa. Las secciones tienen las mismas aristas."""
        def w(m, r):
            f = math.radians(90 - self.ang)
            c, s, tg = r * math.cos(f), r * math.sin(f), math.tan(math.radians(self.ang))
            h2 = self.alma / 2
            y1 = -s - (c - h2) * tg
            if -h >= y1:
                x = max(c - (h - s) / tg, h2)
                bajo = [(-c, -s), (-x, -h), (x, -h), (c, -s)]
                if ancho_en_los_dos:
                    return bajo
                return [(-c, -s), (-x, -h + 1e-3), (-x, -h), (x, -h), (x, -h + 1e-3), (c, -s)]
            return [(-c, -s), (-h2, y1), (-h2, -h), (h2, -h), (h2, y1), (c, -s)]

        def es_ancho(r):
            f = math.radians(90 - self.ang)
            return -h >= -r * math.sin(f) - (r * math.cos(f) - self.alma / 2) * math.tan(math.radians(self.ang))
        ancho_en_los_dos = es_ancho(R) and es_ancho(ro)

        def alambre(m, r):
            a = BRepBuilderAPI_MakeWire()
            f = math.radians(90 - self.ang)
            for g0, g1 in ((-f, math.pi / 2), (math.pi / 2, math.pi + f)):
                gm = (g0 + g1) / 2
                q = [P(m.p(r * math.cos(g), r * math.sin(g))) for g in (g0, gm, g1)]
                a.Add(BRepBuilderAPI_MakeEdge(GC_MakeArcOfCircle(*q).Value()).Edge())
            pts = w(m, r)
            for x, y in zip(pts[:-1], pts[1:]):
                a.Add(BRepBuilderAPI_MakeEdge(P(m.p(*x)), P(m.p(*y))).Edge())
            return a.Wire()
        if h < max(R, ro) * math.sin(math.radians(90 - self.ang)):
            raise ValueError("Boca demasiado cerca de la placa para apoyarla")
        return reglado(alambre(m1, R), alambre(m2, ro))

    # ---------------------------------------------------------------- nudos

    def nudo(self, j, centro, ramas, L, k_ext, k_int, pie=None):
        """ramas: lista de dict(e, r, t, tn, gota). Las secciones se estrechan hacia fuera para acabar dentro del tubo exacto."""
        n = np.asarray(centro, float)
        te, ti = [], []
        almas = 0
        grande = 2.16 * max(x["r"] for x in ramas) > self.p.get("d_circular_max", 8.0)
        for x in ramas:
            e, r, ro = x["e"], x["r"], x["r"] + x["t"]
            b = n + e * L
            tumbada = inclinacion(e) < self.ang - 0.5
            f0 = 0.6 if x["gota"] or not grande else 0.08     # en un nudo grande, también las ramas redondas nacen con techo
            te.append(dict(a=n, b=b, ra=1.08 * r + max(x["tn"], x["t"]) * 1.05, rb=0.9 * ro, techo=x["gota"] or (grande and tumbada), cuna=tumbada, funde=f0, angulo=self.ang + 6.0))
            ti.append(dict(a=n, b=b, ra=1.08 * r, rb=0.9 * r, techo=x["gota"] or (grande and tumbada), funde=f0, angulo=self.ang + 6.0))
            alto = n[2] - 0.9 * ro
            if tumbada and alto > 0.5:                       # debajo sigue el alma exacta, hasta el eje del nudo
                lado = _u(np.cross(Z, e)) * self.alma / 2
                q = [n + lado, n - lado, n - lado + e * (0.4 * L + 1.0), n + lado + e * (0.4 * L + 1.0)]
                self.fuera(prisma([np.array([p[0], p[1], 0.0]) for p in q], [0, 0, alto]), f"Exterior nudo {j}")
                almas += 1
        if almas > 1:
            self.fuera(cilindro([n[0], n[1], 0.0], Z, 0.9 * self.alma, n[2] - 0.9 * min(x["r"] + x["t"] for x in ramas)), f"Exterior nudo {j}")
        if pie:
            te.append(dict(a=n, b=np.array([n[0], n[1], -2.0]), ra=pie * 1.05, rb=pie * 1.05))
        # el centro del nudo es casi una esfera: su techo (si es grande) y su fondo también se cierran al ángulo mínimo
        r_int, r_ext = max(x["ra"] for x in ti), max(x["ra"] for x in te)
        if grande:
            ti.append(dict(a=n, b=n, ra=r_int, rb=r_int, bola=True, techo=True, angulo=self.ang + 10.0))
            te.append(dict(a=n, b=n, ra=r_ext, rb=r_ext, bola=True, techo=True, cuna=not pie, angulo=self.ang + 10.0))
        elif not pie:
            te.append(dict(a=n, b=n, ra=r_ext, rb=r_ext, bola=True, cuna=True, angulo=self.ang + 10.0))
        r_int = min(x["r"] for x in ramas)
        r_ext = min(x["r"] + x["t"] for x in ramas)
        self.pendientes.append((self.ext, te, k_ext, self.finura * r_ext, 0.0, f"Nudo {j} exterior"))
        self.pendientes.append((self.int, ti, k_int, self.finura * r_int, None, f"Canal nudo {j}"))

    def resolver_nudos(self):
        """Ajusta todos los nudos a la vez, cada uno en su proceso. Devuelve sus fichas."""
        ts = [(tramos, k, max(parche, 1.6), self.tol, suelo) for _, tramos, k, parche, suelo, _ in self.pendientes]
        if self.nudos_con is not None:
            rs = self.nudos_con([(*t, p[5]) for t, p in zip(ts, self.pendientes)])
        else:
            rs = nudos.varios(ts)
        for (lista, _, _, _, _, nombre), (s, f) in zip(self.pendientes, rs):
            f["nombre"] = nombre
            self.fichas.append(f)
            lista.append(Pieza(s, nombre))
        self.pendientes = []
        return self.fichas


def abanico(c, r, q, e, medio, h):
    """Pletina de la base: de un disco (c, r) a un frente de anchura 2·medio centrado en q y dirigido según e. Lados tangentes."""
    c, q, e = np.asarray(c, float)[:2], np.asarray(q, float)[:2], np.asarray(e, float)[:2]
    a = q - c
    if e @ np.array([-a[1], a[0]]) < 0:
        e = -e
    pts = []
    for s in (1, -1):
        x = q + s * medio * e - c                            # tangente desde el punto exterior al disco
        d2 = float(x @ x)
        l = math.sqrt(max(d2 - r * r, 0.0))
        per = np.array([-x[1], x[0]]) * s
        pts.append(((x * r * r + per * r * l) / d2 + c, q + s * medio * e))
    (t1, f1), (t2, f2) = pts
    atras = c - _u(a) * r
    z = lambda p: np.array([p[0], p[1], 0.0])
    w = BRepBuilderAPI_MakeWire()
    w.Add(BRepBuilderAPI_MakeEdge(P(z(f1)), P(z(t1))).Edge())
    w.Add(BRepBuilderAPI_MakeEdge(GC_MakeArcOfCircle(P(z(t1)), P(z(atras)), P(z(t2))).Value()).Edge())
    w.Add(BRepBuilderAPI_MakeEdge(P(z(t2)), P(z(f2))).Edge())
    w.Add(BRepBuilderAPI_MakeEdge(P(z(f2)), P(z(f1))).Edge())
    return recto(w.Wire(), [0, 0, h])


def bloque(lo, hi):
    return BRepPrimAPI_MakeBox(P(lo), P(hi)).Shape()
