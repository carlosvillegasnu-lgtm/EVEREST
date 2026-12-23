"""Nudos orgánicos: la única parte del cuerpo que nace en implícito.

Un nudo es la unión suave de varias ramas (conos de extremo redondo) descrita por su campo de distancia. El campo se
convierte en superficies NURBS con el ajuste de Catmull-Clark de EVEREST (subd.py) y se cose en un sólido. Cada rama se
estrecha al alejarse del centro, de modo que su extremo queda dentro del tramo recto exacto (cilindro o gota) y las dos
superficies se cortan en ángulo pequeño pero franco: la unión B-rep es estable y no deja escalón.
"""
import numpy as np

from .. import rebuild, subd
from ..trace import span
from .union import SinSolido

LIB = "EVEREST nudos implícitos (NumPy/SciPy + OpenCascade)"


def _u(v):
    v = np.asarray(v, float)
    return v / np.linalg.norm(v)


def cono_redondo(P, a, b, ra, rb):
    """Distancia con signo a un cono de extremos esféricos (exacta), de a (radio ra) a b (radio rb)."""
    ba = b - a
    l2 = ba @ ba
    rr = ra - rb
    a2 = l2 - rr * rr
    if a2 <= 1e-9:                       # una esfera contiene a la otra
        c, r = (a, ra) if ra >= rb else (b, rb)
        return np.linalg.norm(P - c, axis=-1) - r
    il2 = 1.0 / l2
    pa = P - a
    y = pa @ ba
    z = y - l2
    x2 = ((pa * l2 - ba * y[..., None]) ** 2).sum(-1)
    y2, z2 = y * y * l2, z * z * l2
    k = np.sign(rr) * rr * rr * x2
    d1 = np.sqrt(x2 + z2) * il2 - rb
    d2 = np.sqrt(x2 + y2) * il2 - ra
    d3 = (np.sqrt(x2 * a2 * il2) + y * rr) * il2 - ra
    return np.where(np.sign(z) * a2 * z2 > k, d1, np.where(np.sign(y) * a2 * y2 < k, d2, d3))


def gota_conica(P, a, b, ra, rb, angulo=45.0, techo=True, cuna=False, funde=0.6):
    """Cono redondo con sección en gota: «techo» a dos aguas por arriba y, o, «cuna» invertida por abajo. Los faldones son
    tangentes al círculo y dan la vuelta en los extremos como un cono, así que solo hay arista en la cumbrera, que se redondea."""
    e = _u(b - a)
    up = np.array([0.0, 0.0, 1.0]) - e[2] * e
    n = np.linalg.norm(up)
    d = cono_redondo(P, a, b, ra, rb)
    if n < 0.2:                          # casi vertical: no hay techo que apoyar
        return d
    up /= n
    lado = np.cross(e, up)
    L = np.linalg.norm(b - a)
    pa = P - a
    s = pa @ e
    r = ra + (rb - ra) * np.clip(s / L, 0, 1)
    fuera = np.maximum(np.maximum(-s, s - L), 0)
    # cumbrera redondeada; a partir de «funde» (fracción de la rama) el techo se va fundiendo con el círculo
    h_ = 0.18 + 1.2 * np.clip((s / L - funde) * 2.5, 0, 1.2)
    x, y = np.sqrt((pa @ lado) ** 2 + fuera ** 2 + (h_ * r) ** 2) - 0.4 * h_ * r, pa @ up
    c, sn = np.sin(np.radians(angulo)), np.cos(np.radians(angulo))
    for hay, h in ((techo, y), (cuna, -y)):
        if hay:                          # más allá del punto de tangencia manda el faldón
            d = np.where(h * c - x * sn > 0, np.minimum(d, x * c + h * sn - r), d)
    return d


def bola(P, c, r, angulo=45.0, techo=True, cuna=False):
    """Esfera cerrada por arriba y, o, por abajo con un cono tangente al ángulo mínimo: el centro de un nudo sin voladizos."""
    q = P - c
    d = np.linalg.norm(q, axis=-1) - r
    x = np.sqrt(q[..., 0] ** 2 + q[..., 1] ** 2 + (0.18 * r) ** 2) - 0.07 * r
    k, sn = np.sin(np.radians(angulo)), np.cos(np.radians(angulo))
    for hay, h in ((techo, q[..., 2]), (cuna, -q[..., 2])):
        if hay:
            d = np.where(h * k - x * sn > 0, np.minimum(d, x * k + h * sn - r), d)
    return d


def union_suave(ds, k):
    """Mínimo suave (polinómico cúbico, continuo hasta la segunda derivada) de varias distancias."""
    ds = list(ds)
    d = ds[0]
    for e in ds[1:]:
        h = np.maximum(k - np.abs(d - e), 0) / k
        d = np.minimum(d, e) - h * h * h * k / 6
    return d


def _corte_suave(a, b, k):
    h = np.maximum(k - np.abs(a - b), 0) / k
    return np.maximum(a, b) + h * h * h * k / 6


def campo(tramos, k):
    """Función de distancia del conjunto. tramos: a, b, ra, rb y, si la sección es una gota, techo y, o, cuna, y angulo."""
    def f(P):
        ds = []
        for t in tramos:
            a, b = np.asarray(t["a"], float), np.asarray(t["b"], float)
            if t.get("bola"):
                ds.append(bola(P, a, t["ra"], t.get("angulo", 45.0), t.get("techo"), t.get("cuna")))
            elif t.get("techo") or t.get("cuna"):
                ds.append(gota_conica(P, a, b, t["ra"], t["rb"], t.get("angulo", 45.0), t.get("techo"), t.get("cuna"), t.get("funde", 0.6)))
            else:
                ds.append(cono_redondo(P, a, b, t["ra"], t["rb"]))
        return union_suave(ds, k) if k > 0 else np.minimum.reduce(ds)
    return f


def a_nurbs(f, lo, hi, parche, tolerancia=0.03, visible=None):
    """Superficie cerrada f = 0 como sólido B-rep de parches bicúbicos. Devuelve el sólido y su ficha. visible(X): los puntos que
    quedarán a la vista tras la unión; la desviación se mide ahí (los extremos van dentro de los tubos exactos)."""
    g = parche / 4
    lo = np.asarray(lo, float) - 1.5 * parche
    n = np.ceil((np.asarray(hi, float) + 1.5 * parche - lo) / g).astype(int) + 1
    ejes = [lo[i] + g * np.arange(n[i]) for i in range(3)]
    zz, yy, xx = np.meshgrid(ejes[2], ejes[1], ejes[0], indexing="ij")
    with span(LIB, "campo de distancia"):
        sdf = f(np.stack([xx, yy, zz], -1))
        campo_ = rebuild.Field(sdf, lo, g)
    with span(LIB, "malla de control"):
        V, Q = rebuild._best_cage(campo_, sdf, g, lo, parche)
    m = tolerancia * 0.6
    with span(LIB, "superficie más lisa dentro de la tolerancia"):
        C, M, _, _ = subd.fit(V, Q, campo_, lambda X: np.full(len(X), -m), lambda X: np.full(len(X), m), iters=40, best=True)
        redes = subd.polish((M @ C).reshape(-1, 4, 4, 3), Q, len(C))
        X = subd.points(redes).reshape(-1, 3)
        d = f(X)
        v = visible(X) if visible is not None else np.ones(len(X), bool)
        ang, _ = subd.edge_angles(redes, Q, len(C))
    with span(LIB, "coser parches"):
        solido, piezas = rebuild._solids(rebuild._sew(redes))
    return solido, {"parches": len(redes), "piezas": piezas, "desviacion_max_mm": float(np.abs(d[v]).max()),
                    "desviacion_p95_mm": float(np.percentile(np.abs(d[v]), 95)), "desviacion_max_oculta_mm": float(np.abs(d[~v]).max()) if (~v).any() else 0.0, "angulo_max_grados": float(ang.max()),
                    "angulo_p95_grados": float(np.percentile(ang, 95))}


def a_la_vista(X, tramos, suelo=None):
    """Puntos que se verán tras la unión: por encima de la placa y antes de meterse en el tubo exacto de su rama."""
    mejor, s_ = np.full(len(X), 1e9), np.zeros(len(X))
    for t in tramos:
        if t.get("bola"):
            continue
        a, e = np.asarray(t["a"], float), np.asarray(t["b"], float) - np.asarray(t["a"], float)
        s = np.clip((X - a) @ e / (e @ e), 0, None)
        d = np.linalg.norm(X - a - np.minimum(s, 1)[:, None] * e, axis=1)
        m = d < mejor
        mejor[m], s_[m] = d[m], s[m]
    return (s_ < 0.55) & (X[:, 2] > (suelo + 0.02 if suelo is not None else -1e9))


def nudo(tramos, k, parche, tolerancia=0.03, suelo=None):
    """Nudo orgánico como sólido B-rep. Con «suelo», lo que baje de esa cota se corta con un plano."""
    P = np.array([t[e] for t in tramos for e in ("a", "b")], float)
    R = np.array([t[r] for t in tramos for r in ("ra", "rb")], float) * 1.45
    lo, hi = (P - R[:, None]).min(0), (P + R[:, None]).max(0)
    f = campo(tramos, k)
    corta = suelo is not None and lo[2] < suelo + 0.5
    if corta:                                # se genera algo más abajo de la placa, con fondo redondeado, y se corta en ella
        fondo = suelo - 1.5 * parche
        g = f
        lo[2] = fondo
        f = lambda X: _corte_suave(g(X), fondo - X[..., 2], parche)
    visible = lambda X: a_la_vista(X, tramos, suelo)
    fallo, mejor = None, None
    for q in (1.0, 0.88, 1.12, 0.77):                        # otra malla de control si la primera no cierra o sale doblada
        try:
            s, ficha = a_nurbs(f, lo, hi, parche * q, tolerancia, visible)
        except ValueError as e:
            fallo = e
            continue
        if ficha["piezas"] != 1:
            fallo = ValueError(f"El nudo ha salido en {ficha['piezas']} trozos")
            continue
        nota = max(ficha["desviacion_max_mm"] / (6 * tolerancia), ficha["angulo_max_grados"] / 12.0)
        if mejor is None or nota < mejor[0]:
            mejor = (nota, s, ficha)
        if nota <= 1:
            break
    if mejor is None:
        raise SinSolido(f"No se pudo ajustar la superficie del nudo: {fallo}")
    nota, s, ficha = mejor
    ficha["aviso"] = "" if nota <= 1 else f"superficie mejorable: desviación {ficha['desviacion_max_mm']:.2f} mm, arista de {ficha['angulo_max_grados']:.0f}°"
    if corta:
        from OCP.BRepAlgoAPI import BRepAlgoAPI_Cut
        from OCP.BRepPrimAPI import BRepPrimAPI_MakeBox
        from OCP.gp import gp_Pnt
        caja = BRepPrimAPI_MakeBox(gp_Pnt(*(lo - 50)), gp_Pnt(hi[0] + 50, hi[1] + 50, suelo)).Shape()
        s = BRepAlgoAPI_Cut(s, caja).Shape()
    return s, ficha


def _uno(a):
    from .. import brep
    tramos, k, parche, tol, suelo, ruta = a
    s, f = nudo(tramos, k, parche, tol, suelo)
    brep.save(s, ruta)
    return f


def varios(lista):
    """Varios nudos a la vez. lista: (tramos, k, parche, tolerancia, suelo). Mismo resultado que uno detrás de otro."""
    import multiprocessing
    import os
    import tempfile
    from concurrent.futures import ProcessPoolExecutor
    from concurrent.futures.process import BrokenProcessPool

    from .. import brep
    if not lista:
        return []
    with tempfile.TemporaryDirectory() as tmp:
        ts = [(*t, os.path.join(tmp, f"{i}.brep")) for i, t in enumerate(lista)]
        fs = None
        if len(ts) > 1:
            try:
                with ProcessPoolExecutor(min(len(ts), os.cpu_count() or 1), mp_context=multiprocessing.get_context("spawn")) as ex:
                    fs = list(ex.map(_uno, ts))
            except (OSError, BrokenProcessPool, ImportError):
                fs = None
        if fs is None:
            fs = [_uno(t) for t in ts]
        return [(brep.load(t[-1]), f) for t, f in zip(ts, fs)]
