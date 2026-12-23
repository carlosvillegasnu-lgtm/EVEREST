"""La misma familia «manifold» cuando el proceso es mecanizado: un bloque con taladros rectos que se cruzan y tapones.

El proceso cambia la pieza desde el principio: no hay nudos orgánicos ni codos suaves, los diámetros son los de las brocas y
todo el cuerpo es B-rep exacto (planos, cilindros y conos).
"""
import math
import time

import numpy as np

from . import fabricacion as fab
from . import fisica as fis
from . import geometria as geo
from . import trazado as tr
from . import union
from .manifold import preparar
from .reglas import Cuaderno, regla
from .trazado import _norma

PUNTA = 1 / math.tan(math.radians(59))       # largo de la punta de una broca de 118° por mm de radio


@regla("CNC-01", "dimensiona", "Codo vivo entre dos taladros", "ζ = 1,2 a 90°", "Idelchik, diagrama 6-5 (codo de canto vivo)", "ángulo de 90°", "CFD", "ζ")
def zeta_codo_vivo(angulo):
    return 1.2 * (angulo / 90.0) ** 1.5


class ProblemaCNC(tr.Problema):
    """Mismo modelo 1D, con los codos vivos que deja el cruce de dos taladros."""
    codo_vivo = staticmethod(zeta_codo_vivo)


def _eje(n):
    return int(np.argmax(np.abs(n)))


def _planta(bocas, tam, perfil, pared):
    """Decide la galería y los taladros de unión. Devuelve el eje de la galería, sus coordenadas y el punto de entrada en ella."""
    ent, sal = bocas[0], bocas[1:]
    ns = np.asarray(sal[0]["dir"], float)
    if any(not np.allclose(b["dir"], ns) for b in sal):
        raise ValueError("Bloque mecanizado: de momento todas las salidas tienen que ir en la misma cara")
    w = _eje(ns)
    P = np.array([b["pos"] for b in sal], float)
    otros = [k for k in range(3) if k != w]
    ne = np.asarray(ent["dir"], float)
    if len(sal) > 1:
        u = max(otros, key=lambda k: np.ptp(P[:, k]))
    else:
        u = _eje(ne) if _eje(ne) != w else max(otros, key=lambda k: tam[k])
    v = [k for k in otros if k != u][0]
    if np.ptp(P[:, v]) > 0.5:
        raise ValueError("Bloque mecanizado: las salidas tienen que ir en línea")
    return u, v, w


def disenar(enc, cal=None, K=None, sol=None, cuaderno=None, **_):
    t0 = time.time()
    perfil = fab.perfil(enc["proceso"], enc["material"], enc["maquina"])
    perfil = {**perfil, "angulo_min": 45.0, "d_circular_max": 1e9, "sobrematerial": 0.0, "espesor_alma": 3.0, "holgura_borde": 0.0}
    K = K or {}
    cu = cuaderno or Cuaderno()
    with cu:
        lo, hi = np.array(enc["espacio"]["min"]), np.array(enc["espacio"]["max"])
        if fab.cabe_en_maquina(*(hi - lo), *perfil["placa"], 0.0) < 0:
            raise ValueError("El espacio pedido no cabe en la máquina")
        sis, pr0, bocas, ancl = preparar(enc, perfil, np.eye(3), cal)
        pr = ProblemaCNC(enc, perfil, bocas, pr0.obst, ancl, [np.zeros(3), sis.tam], cal)
        for b in bocas:
            b["d_canal_max"] = b["d_taladro"] - 0.5
    ent, sal = bocas[0], bocas[1:]
    u, v, w = _planta(bocas, sis.tam, perfil, 3.0)
    ns, ne = np.asarray(sal[0]["dir"], float), np.asarray(ent["dir"], float)
    n = len(sal)
    q = pr.q
    brocas = np.array(fab.BROCAS, float)

    def broca_min(d):
        s = brocas[brocas >= d - 1e-6]
        if len(s) == 0:
            raise ValueError("El caudal pide una broca de más de 32 mm")
        return float(s[0])
    kpared = max([1.0] + [x for z, x in K.items() if z != "base"])

    def pared(d, donde=""):
        t = fis.espesor_por_presion(pr.p_mpa, d / 2, pr.adm, 2.0, donde=donde) * kpared
        return fab.pared_fabricable(t, perfil["pared_min"], donde=donde)

    # ---- posiciones: alinear lo que se pueda antes de añadir taladros de unión
    dg0 = broca_min(fis.diametro_por_velocidad(q.sum(), 0.6 * enc["velocidad_max"]))
    vs = float(sal[0]["pos"][v])
    if abs(ent["pos"][v] - vs) > 0.01 and _eje(ne) != v:
        if v == 2 and ent.get("altura_libre"):
            ent["pos"][v] = vs
        elif v == 2 and all(b.get("altura_libre") for b in sal):
            vs = float(ent["pos"][v])
            for b in sal:
                b["pos"][v] = vs
    hondo = sal[0]["prof"] + sal[0]["d_taladro"] / 2 * PUNTA + dg0 / 2 + 2.0          # profundidad de la galería bajo la cara de salidas
    cara_s = float(sal[0]["pos"][w])
    wg = cara_s - ns[w] * hondo
    if _eje(ne) != w:                                        # la entrada fija la altura de la galería, o la galería la de la entrada
        if w == 2 and ent.get("altura_libre"):
            z = min(max(wg, ent["d_boca"] / 2 + 1.0), sis.tam[2] - ent["d_boca"] / 2 - 1.0)
            ent["pos"][2] = z
        wg = float(ent["pos"][w])
        if abs(cara_s - wg) < hondo - 0.5:
            raise ValueError(f"La entrada está demasiado cerca de la cara de salidas para que las roscas no se crucen: sepárala {hondo:.0f} mm")
    us = [float(b["pos"][u]) for b in sal]

    def punto(cu_, cv=None, cw=None):
        x = np.zeros(3)
        x[u], x[v], x[w] = cu_, vs if cv is None else cv, wg if cw is None else cw
        return x
    union_ = None                                            # taladro de unión, con tapón
    if _eje(ne) == u:
        if abs(ent["pos"][v] - vs) < 0.01:
            ue, camino_e = None, []                          # la propia entrada es la galería
        else:
            ue = float(ent["pos"][u] - ne[u] * (ent["prof"] + ent["d_taladro"] / 2 * PUNTA + dg0))
            union_ = (punto(ue, float(ent["pos"][v])), punto(ue))
            camino_e = [punto(ue, float(ent["pos"][v]))]
    elif _eje(ne) == v:
        ue, camino_e = float(ent["pos"][u]), []
    else:
        ue = float(ent["pos"][u])
        if abs(ent["pos"][v] - vs) < 0.01:
            camino_e = []
        else:
            union_ = (punto(ue, float(ent["pos"][v])), punto(ue))
            camino_e = [punto(ue, float(ent["pos"][v]))]

    # ---- árbol: los nudos están donde cada salida corta la galería
    orden = sorted(range(n), key=lambda i: us[i])
    if ue is None:
        if ne[u] > 0:
            orden = orden[::-1]
        izq, der, centro = [], orden, []
        u0 = None
    else:
        izq = [i for i in orden if us[i] < ue - 0.5][::-1]
        der = [i for i in orden if us[i] > ue + 0.5]
        centro = [i for i in orden if abs(us[i] - ue) <= 0.5]
        u0 = ue

    def cadena(l):
        return l[0] if len(l) == 1 else [l[0], cadena(l[1:])]
    pos_n = []

    def nodos(l):
        return [] if len(l) <= 1 else [us[l[0]]] + nodos(l[1:])
    if u0 is None:
        arbol = cadena(der)
        pos_n = nodos(der)
    else:
        ramas = [r for r in (centro, izq, der) if r]
        if len(ramas) == 1 and not centro:
            arbol, pos_n = cadena(ramas[0]), nodos(ramas[0])
            camino_e = [*camino_e, punto(u0)]
        elif len(ramas) == 1:
            arbol, pos_n = centro[0], []
            camino_e = [*camino_e, punto(u0)] if camino_e or _eje(ne) != w else []
        else:
            arbol, pos_n = [cadena(r) for r in ramas], [u0] + [x for r in ramas for x in nodos(r)]
    red = tr.Red(arbol, bocas, q)
    N = np.array([punto(x) for x in pos_n]).reshape(-1, 3)

    def ejes(d):
        E = []
        for k, (o, dest) in enumerate(red.tramos):
            fin_e = np.asarray(ent["pos"], float) - ne * (ent["prof"])
            if dest[0] == "s":
                b = sal[dest[1]]
                p1 = np.asarray(b["pos"], float) - ns * b["prof"]
                pie = punto(us[dest[1]])
            if o is None:
                pts = [fin_e] + camino_e
                pts += [N[dest[1]]] if dest[0] == "n" else [pie, p1]
            elif dest[0] == "n":
                pts = [N[o], N[dest[1]]]
            else:
                pts = [N[o], pie, p1]
            limpio = [np.asarray(pts[0], float)]
            for p in pts[1:]:
                if _norma(p - limpio[-1]) > 1e-3:
                    limpio.append(np.asarray(p, float))
            E.append((limpio, 0.0, pared(d[k])))
        return E
    pr.ejes = lambda red_, N_, d: ejes(d)

    # ---- brocas: una para la galería (y la entrada) y una por salida
    hojas = {dest[1]: k for k, (_, dest) in enumerate(red.tramos) if dest[0] == "s"}
    gal = [k for k in range(len(red.tramos)) if k not in hojas.values() or red.tramos[k][0] is None]
    vmax = enc["velocidad_max"]
    ds_min = {i: broca_min(max(fis.diametro_por_velocidad(q[i], vmax), perfil["canal_min"])) for i in range(n)}
    dg_min = broca_min(max(fis.diametro_por_velocidad(q.sum(), vmax), perfil["canal_min"]))
    dg_max = min(ent["d_canal_max"], 40.0)

    def monta(dg, dh):
        d = np.zeros(len(red.tramos))
        d[gal] = dg
        for i, k in hojas.items():
            if k not in gal:
                d[k] = dh[i]
        return d

    def reequilibra(d_, zcal=None):
        cam = [red.camino(i) for i in range(n)]
        dg = float(d_[gal[0]]) if gal else dg_min
        dh = [float(d_[hojas[i]]) for i in range(n)]
        p0, cerca = None, 0.0 if zcal is None else 3.0       # los coeficientes medidos solo valen cerca de las brocas con que se midieron

        def nota(dg, dh):
            nonlocal p0
            d = monta(dg, dh)
            p = np.array([pr.perdidas(red, ejes(d), d, None, zcal)[c].sum() for c in cam])
            p0 = p0 or p.max()
            return (enc["pesos"]["perdida"] * p.mean() / p0 + 0.02 * enc["pesos"]["masa"] * dg + 60 * float(np.var(p)) / p.mean() ** 2 + 4 * pr.exceso_areas(red, d)
                    + cerca * float((np.log(d / d_) ** 2).sum()))
        ops = []
        for g in brocas[(brocas >= dg_min - 1e-6) & (brocas <= dg_max + 1e-6)]:      # una galería cada vez y, con ella, las salidas
            h, m = list(dh), nota(float(g), dh)
            for _i in range(4):
                antes = m
                for i in range(n):
                    if hojas[i] in gal:
                        continue
                    for b in brocas[(brocas >= ds_min[i] - 1e-6) & (brocas <= sal[i]["d_canal_max"] + 1e-6)]:
                        y = h[:i] + [float(b)] + h[i + 1:]
                        x = nota(float(g), y)
                        if x < m - 1e-9:
                            m, h = x, y
                if m > antes - 1e-6:
                    break
            ops.append((m, float(g), h))
        _, dg, dh = min(ops)
        return monta(dg, dh)
    pr.castigo = lambda red_, E_, d_, motivos=None: 0.0
    if sol is None:
        d = reequilibra(monta(max(dg0, dg_min), [ds_min[i] for i in range(n)]))
        sol = {"nombre": "taladros", "red": red, "N": N, "d": d, "alturas": [], **tr.evaluar(pr, red, N, d)}
    else:
        sol = {**sol, "red": red, "N": N}
    d = sol["d"]
    with cu:
        g = _construir(enc, perfil, sis, pr, bocas, ancl, sol, dict(u=u, v=v, w=w, punto=punto, us=us, ue=ue, union=union_, wg=wg, vs=vs, gal=gal, hojas=hojas,
                                                                    ejes=ejes, pared=pared), K)
        fab.rugosidad_equivalente(perfil["rugosidad_um"], perfil["ks_por_ra"])
        fis.tension_admisible(perfil["mat"]["sy"], perfil["mat"]["su"], enc["seguridad"], enc["temperatura_c"], perfil["mat"]["T_max"])
        pr.perdidas(red, g["E"], d)
        for k, x in enumerate(red.q):
            fis.velocidad(x, d[k], vmax, donde=f"tramo {k}")
        pr.exceso_areas(red, d)
    g["tiempos"] = {"total_s": round(time.time() - t0, 1)}
    return dict(pieza=g, sol=sol, candidatos=[sol], orientacion={"nombre": "+Z", "motivo": "bloque amarrado por la base"}, perfil=perfil, sis=sis, pr=pr,
                bocas=bocas, anclajes=ancl, cuaderno=cu, reequilibra=lambda red_, N_, d_, z: reequilibra(d_, z))


def _tapon(d):
    for r, (mayor, taladro, prof) in fab.ROSCAS_G.items():
        if taladro >= d + 0.5:
            return r, taladro, prof
    raise ValueError("No hay tapón para una galería tan grande")


def _construir(enc, perfil, sis, pr, bocas, ancl, sol, c, K):
    red, d = sol["red"], sol["d"]
    E = c["ejes"](d)
    u, v, punto, us = c["u"], c["v"], c["punto"], c["us"]
    ent, sal = bocas[0], bocas[1:]
    ns, ne = np.asarray(sal[0]["dir"], float), np.asarray(ent["dir"], float)
    dg = float(d[c["gal"][0]]) if c["gal"] else float(d[0])
    t = c["pared"](dg, "galería")
    esp = [c["pared"](x, f"tramo {k}") for k, x in enumerate(d)]
    # extremos de la galería y por dónde se taladra
    a, b = min(us + ([c["ue"]] if c["ue"] is not None else [])), max(us + ([c["ue"]] if c["ue"] is not None else []))
    coaxial = c["ue"] is None
    lo, hi = np.full(3, 1e9), np.full(3, -1e9)

    def mete(p, r):
        nonlocal lo, hi
        lo, hi = np.minimum(lo, np.asarray(p) - r), np.maximum(hi, np.asarray(p) + r)
    for x in bocas:                                          # la cara de cada boca y su contorno
        n = np.asarray(x["dir"], float)
        r = np.where(np.abs(n) > 0.5, 0.0, x["d_boca"] / 2)
        mete(np.asarray(x["pos"], float), r)
        mete(np.asarray(x["pos"], float) - n * (x["prof"] + x["d_taladro"] / 2 * PUNTA + 2.0), 0.0)
    mete(punto(a), dg / 2 + t)
    mete(punto(b), dg / 2 + t)
    tapones = []
    rosca, dt, pt = _tapon(dg)
    if not coaxial and b - a > 0.5:                          # galería propia: se taladra desde el lado con sitio y se tapa
        lado = 1 if sis.tam[u] - b >= a else -1
        fin = (b if lado > 0 else a) + lado * (dg / 2 + pt + dt / 2 * PUNTA + 1.5)
        fin = min(max(fin, 0.0), sis.tam[u])
        mete(punto(fin), 0.0)
        mete(punto(fin), np.where(np.arange(3) == u, 0.0, dt / 2 + max(t, 2.5)))
        tapones.append(dict(eje=u, lado=lado, base=punto(0.0), hasta=(a if lado > 0 else b)))
    if c["union"] is not None:
        p0, p1 = c["union"]
        lado = 1 if p0[v] > p1[v] else -1
        mete(p0, 0.0)
        x = p0.copy()
        x[v] += lado * (dg / 2 + pt + dt / 2 * PUNTA + 1.5)
        mete(np.clip(x, 0, sis.tam), np.where(np.arange(3) == v, 0.0, dt / 2 + max(t, 2.5)))
        tapones.append(dict(eje=v, lado=lado, base=p0, hasta=float(p1[v])))
    # caras con boca: las del espacio
    for x in bocas:
        n = np.asarray(x["dir"], float)
        k = _eje(n)
        if n[k] > 0:
            hi[k] = x["pos"][k]
        else:
            lo[k] = x["pos"][k]
    lo[2] = 0.0
    if (lo < -1e-6).any() or (hi > sis.tam + 1e-6).any():
        falta = np.maximum(-lo, 0) + np.maximum(hi - sis.tam, 0)
        raise ValueError("El bloque no cabe con las paredes que pide la presión: faltan " + ", ".join(f"{x:.0f} mm en {'xyz'[i]}" for i, x in enumerate(falta) if x > 0.01))
    # ---- taladros
    herr, taladros = [], []

    def taladro(p, e, L, dd, nombre):
        herr.append(union.Pieza(geo.cilindro(np.asarray(p, float) - e * 2.0, e, dd / 2, L + 2.0), nombre))
        herr.append(union.Pieza(geo.cono(np.asarray(p, float) + e * L, e, dd / 2, 0.0, dd / 2 * PUNTA), nombre))
        fab.esbeltez_taladro(L, dd, perfil["esbeltez_max"], donde=nombre)
        taladros.append({"nombre": nombre, "d_mm": dd, "largo_mm": round(float(L), 2), "desde": np.asarray(p).round(3).tolist(), "direccion": e.tolist()})
    L_e = {True: abs((b if ne[u] < 0 else a) - ent["pos"][u])}.get(coaxial)
    destino = c["union"][0] if c["union"] is not None else punto(c["ue"] if c["ue"] is not None else 0.0)
    if L_e is None:
        L_e = abs(float((destino - np.asarray(ent["pos"], float)) @ ne))
    taladro(np.asarray(ent["pos"], float), -ne, L_e, dg, "Canal galería" if coaxial else "Canal Entrada")
    for i, x in enumerate(sal):
        dd = float(d[c["hojas"][i]])
        taladro(np.asarray(x["pos"], float), -ns, abs(float((punto(us[i]) - np.asarray(x["pos"], float)) @ ns)), dd, f"Canal {x['nombre']}")
    bt = []
    for j, x in enumerate(tapones):
        e = np.zeros(3)
        e[x["eje"]] = -x["lado"]
        p = x["base"].copy()
        p[x["eje"]] = hi[x["eje"]] if x["lado"] > 0 else lo[x["eje"]]
        taladro(p, e, abs(p[x["eje"]] - x["hasta"]), dg, "Canal galería" if x["eje"] == u else "Canal unión")
        bt.append(dict(nombre=f"Tapón {j + 1}", pos=p, dir=-e, rosca=rosca, d_taladro=dt, prof=pt, d_boca=dt + 5))
    roscas = []
    for x in bocas + bt:
        n, rt = np.asarray(x["dir"], float), x["d_taladro"] / 2
        roscas += [union.Pieza(geo.cilindro(np.asarray(x["pos"], float) + n * 2, -n, rt, x["prof"] + 2), f"Rosca {x['nombre']} {x['rosca']}"),
                   union.Pieza(geo.cono(np.asarray(x["pos"], float) - n * x["prof"], -n, rt, 0.0, rt * PUNTA), f"Rosca {x['nombre']} {x['rosca']}")]
    # ---- anclajes: taladros pasantes verticales donde no estorban; si hace falta, el bloque crece
    libres = [x for x in ancl if x.get("auto")]
    segs = [(np.asarray(q["desde"]), np.asarray(q["desde"]) + np.asarray(q["direccion"]) * q["largo_mm"], q["d_mm"] / 2) for q in taladros]
    segs += [(np.asarray(x["pos"], float), np.asarray(x["pos"], float) - np.asarray(x["dir"], float) * x["prof"], x["d_boca"] / 2) for x in bocas + bt]
    if ancl:
        rc = ancl[0]["d_cabeza"] / 2 + 1.5
        gx, gy = np.meshgrid(np.arange(rc, sis.tam[0] - rc + 1e-6, 1.0), np.arange(rc, sis.tam[1] - rc + 1e-6, 1.0), indexing="ij")
        C = np.stack([gx.ravel(), gy.ravel()], 1)
        ok = np.ones(len(C), bool)
        for p, q_, r in segs:
            e = (q_ - p)[:2]
            s = np.clip((C - p[:2]) @ e / max(float(e @ e), 1e-9), 0, 1)
            arriba = max(p[2], q_[2]) >= hi[2] - 1.0         # boca en la cara de arriba: la cabeza del tornillo no la pisa
            ok &= np.linalg.norm(C - p[:2] - s[:, None] * e, axis=1) > r + (rc if arriba else ancl[0]["d_paso"] / 2 + 2.5)
        for o in pr.obst:
            if isinstance(o, tr.Cilindro) and o.eje == 2 and not any(o.nombre == x["nombre"] for x in ancl):
                ok &= np.linalg.norm(C - o.p[:2], axis=1) > o.r + rc
        puestos = []
        esquinas = [(0, 0), (1, 1), (1, 0), (0, 1)] if len(libres) != 1 else [(0.5, 0)]
        for i, x in enumerate(libres):
            fx, fy = esquinas[i % 4]
            meta = np.array([lo[0] + rc + fx * (hi[0] - lo[0] - 2 * rc), lo[1] + rc + fy * (hi[1] - lo[1] - 2 * rc)])
            crece = np.maximum(lo[:2] - (C - rc), 0).sum(1) + np.maximum((C + rc) - hi[:2], 0).sum(1)
            nota = np.linalg.norm(C - meta, axis=1) + 4.0 * crece + np.where(ok, 0, 1e6)
            for q_ in puestos:
                nota += np.where(np.linalg.norm(C - q_, axis=1) < 2 * rc + 1, 1e6, 0)
            m = int(np.argmin(nota))
            if nota[m] > 1e5:
                raise ValueError("No hay sitio para los tornillos de anclaje en el bloque: amplía el espacio")
            puestos.append(C[m])
            x["pos"] = np.array([*C[m], 0.0])
        for x in ancl:
            for k in (0, 1):
                fija = [y for y in bocas if _eje(np.asarray(y["dir"])) == k]
                if not any(y["dir"][k] < 0 for y in fija):
                    lo[k] = min(lo[k], x["pos"][k] - rc)
                if not any(y["dir"][k] > 0 for y in fija):
                    hi[k] = max(hi[k], x["pos"][k] + rc)
    pasos = [union.Pieza(geo.cilindro([x["pos"][0], x["pos"][1], -1.0], [0, 0, 1], x["d_paso"] / 2, hi[2] + 2.0), f"Taladro {x['nombre']} {x['tornillo']}") for x in ancl]
    for o in pr.obst:                                        # el bloque respeta los huecos pedidos
        if isinstance(o, tr.Cilindro) and not any(o.nombre == x["nombre"] for x in ancl):
            e = np.zeros(3)
            e[o.eje] = 1.0
            for p, q_, r in segs:
                if tr.dist_segmentos(p, q_, o.a, o.b) < r + o.r + perfil["pared_min"]:
                    raise ValueError(f"Un taladro cruza «{o.nombre}»: mueve las bocas o el obstáculo")
            pasos.append(union.Pieza(geo.cilindro(o.a - e, e, o.r, o.hi - o.lo + 2.0), f"Taladro {o.nombre}"))
        elif isinstance(o, tr.Caja):
            pasos.append(union.Pieza(geo.bloque(o.lo, o.hi), f"Taladro {o.nombre}"))
    cuerpo = union.Pieza(geo.bloque(lo, hi), "Exterior bloque")
    final = union.unificar(union.restar(cuerpo, herr + roscas + pasos, "taladrar el bloque"))
    f = union.ficha(final)
    if f["solidos"] != 1 or not f["valido"]:
        raise ValueError("El bloque no ha salido en un solo sólido válido")
    caja = union.Pieza(geo.bloque(lo, hi), "x")
    from OCP.BRepAlgoAPI import BRepAlgoAPI_Common
    dentro = union._op(BRepAlgoAPI_Common, [caja], [union.fundir(herr + roscas, "unir los taladros")], 0)
    z = [max(0.9 * dg, 6.0)] * red.nudos
    return dict(final=final, impreso=final, dentro=dentro, ficha=f, ficha_impreso=f, nudos=[], espesores=esp, espesor_nudos=[t] * red.nudos,
                espesor_regla={**{f"tramo {k}": x for k, x in enumerate(esp)}, **{f"nudo {j}": t for j in range(red.nudos)}}, gota=[False] * len(d), zonas=z, E=E,
                pilotos={}, taladros=taladros, tapones=bt, bloque={"min": lo.tolist(), "max": hi.tolist()})
