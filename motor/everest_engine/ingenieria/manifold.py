"""Familia «manifold»: una entrada, varias salidas, LPBF. Del encargo completo a dos sólidos: el que se imprime y el final."""
import math
import time

import numpy as np

from .. import brep
from . import fabricacion as fab
from . import geometria as geo
from . import trazado as tr
from . import union
from .reglas import Cuaderno
from .trazado import _norma, _u, inclinacion


# ---------------------------------------------------------------- sistema de la placa

def orientar(enc, perfil):
    """Elige qué lado del encargo va sobre la placa. Con anclajes, su base: así sale plana y sin soportes."""
    lo, hi = np.array(enc["espacio"]["min"]), np.array(enc["espacio"]["max"])
    pl = perfil["placa"]
    ops = []
    for nombre, R in fab.orientaciones():
        d = np.abs(R @ (hi - lo))
        cabe = fab.cabe_en_maquina(d[0], d[1], d[2], *pl, perfil["holgura_borde"])
        dirs = [R @ np.array(b["dir"]) for b in [enc["entrada"]] + enc["salidas"]]
        horiz = sum(abs(n[2]) < 0.5 for n in dirs)
        abajo = sum(n[2] < -0.5 for n in dirs)
        ops.append(dict(nombre=nombre, R=R, cabe=cabe >= 0, margen=cabe, horizontales=horiz, abajo=abajo, alto=float(d[2]),
                        nota=horiz + 0.5 * max(0, abajo - 1) + d[2] / 200))
    if enc["anclajes"]:
        elegida = ops[0]
        motivo = "la base de los anclajes va sobre la placa: sale plana y sin soportes"
    elif enc.get("orientacion"):
        elegida = next((o for o in ops if o["nombre"] == enc["orientacion"].replace("-", "−")), None)
        if elegida is None:
            raise ValueError("Orientación desconocida: usa +X, −X, +Y, −Y, +Z o −Z")
        motivo = "dada en el encargo"
    else:
        elegida = min([o for o in ops if o["cabe"]] or ops, key=lambda o: o["nota"])
        motivo = "menos bocas tumbadas y menor altura"
    if not elegida["cabe"]:
        raise ValueError(f"El espacio pedido no cabe en la máquina ({pl[0]:g} × {pl[1]:g} × {pl[2]:g} mm): faltan {-elegida['margen']:.0f} mm")
    return elegida, motivo


class Sistema:
    """Cambio entre el encargo y la placa."""
    def __init__(self, enc, R):
        lo, hi = np.array(enc["espacio"]["min"]), np.array(enc["espacio"]["max"])
        c = np.array([R @ np.where([(i >> k) & 1 for k in range(3)], hi, lo) for i in range(8)])
        self.R, self.t = R, -c.min(0)
        self.tam = c.max(0) - c.min(0)

    def p(self, x):
        return self.R @ np.asarray(x, float) + self.t

    def v(self, x):
        return np.round(self.R @ np.asarray(x, float), 12)

    def vuelve(self, forma):
        m = np.eye(4)
        m[:3, :3] = self.R.T
        m[:3, 3] = -self.R.T @ self.t
        return m if forma is None else brep.transform(forma, m[:3].ravel())


def preparar(enc, perfil, R, cal=None):
    s = Sistema(enc, R)
    bocas = []
    for b in [enc["entrada"]] + enc["salidas"]:
        c = {**b, "pos": s.p(b["pos"]), "dir": s.v(b["dir"])}
        if abs(c["dir"][2]) < 0.5:
            c["d_canal_max"] = fab.canal_en_boca_horizontal(b["d_taladro"], perfil["sobrematerial"], perfil["d_circular_max"], perfil["angulo_min"])
        bocas.append(c)
    obst = []
    for i, o in enumerate(enc["obstaculos"]):
        nom = o.get("nombre", f"Obstáculo {i + 1}")
        if o.get("tipo") == "cilindro" and "x" in o:         # columna vertical del encargo
            a, b = s.p([o["x"], o["y"], enc["espacio"]["min"][2]]), s.p([o["x"], o["y"], enc["espacio"]["max"][2]])
            eje = int(np.argmax(np.abs(b - a)))
            obst.append(tr.Cilindro(a, eje, o["d"] / 2, min(a[eje], b[eje]), max(a[eje], b[eje]), nom))
        elif o.get("tipo") == "caja":
            a, b = s.p(o["min"]), s.p(o["max"])
            obst.append(tr.Caja(np.minimum(a, b), np.maximum(a, b), nom))
        else:
            raise ValueError(f"{nom}: tiene que ser un cilindro (x, y, d) o una caja (min, max)")
    ancl = [{**a, "pos": s.p(a["pos"])} for a in enc["anclajes"]]
    for a in ancl:
        if not a.get("auto"):                                # el tornillo tiene que poder entrar desde arriba
            obst.append(tr.Cilindro(a["pos"], 2, a["d_cabeza"] / 2 + 0.5, 0.0, s.tam[2], a["nombre"]))
    return s, tr.Problema(enc, perfil, bocas, obst, ancl, [np.zeros(3), s.tam], cal), bocas, ancl


# ---------------------------------------------------------------- anclajes que elige EVEREST

def apoyos(red, E, d, N, amin):
    """Segmentos en planta de lo que ya toca la placa: tramos tumbados y bocas de abajo."""
    out = []
    for k in range(len(d)):
        pts, _, t = E[k]
        for a, b in zip(pts[:-1], pts[1:]):
            if _norma(b - a) > 1e-6 and inclinacion(_u(b - a)) < amin - 0.5:
                out.append((a[:2], b[:2], d[k] / 2 + t))
    return out


def _cerca(p, a, b):
    e = b - a
    s = min(1.0, max(0.0, float((p - a) @ e) / max(float(e @ e), 1e-12)))
    q = a + s * e
    return q, _norma(p - q)


def situar_anclajes(pr, red, E, d, ancl, aps, tam):
    """Coloca los anclajes que el usuario no fijó: donde entra el tornillo, cerca de lo que ya se apoya y separados entre sí."""
    libres = [a for a in ancl if a.get("auto")]
    if not libres:
        return
    segs = [(a, b, d[k] / 2 + E[k][2]) for k in range(len(d)) for a, b in zip(E[k][0][:-1], E[k][0][1:])]
    segs += [(np.asarray(b["pos"], float), np.asarray(b["pos"], float) - np.asarray(b["dir"], float) * b["prof"], b["d_boca"] / 2) for b in pr.bocas]
    rp = libres[0]["d_cabeza"] / 2 + 3.5
    paso = 2.0
    gx, gy = np.meshgrid(np.arange(rp, tam[0] - rp + 1e-6, paso), np.arange(rp, tam[1] - rp + 1e-6, paso), indexing="ij")
    C = np.stack([gx.ravel(), gy.ravel()], 1)
    libre = np.full(len(C), 1e9)
    for a, b, r in segs:
        e = (b - a)[:2]
        s = np.clip(((C - a[:2]) @ e) / max(float(e @ e), 1e-9), 0, 1)
        libre = np.minimum(libre, np.linalg.norm(C - a[:2] - s[:, None] * e, axis=1) - r)
    for o in pr.obst:
        if isinstance(o, tr.Cilindro) and o.eje == 2:
            libre = np.minimum(libre, np.linalg.norm(C - o.p[:2], axis=1) - o.r - 3.5)
        elif isinstance(o, tr.Caja):
            libre = np.minimum(libre, np.linalg.norm(np.maximum(np.maximum(o.lo[:2] - C, C - o.hi[:2]), 0), axis=1) - 3.5)
    ok = libre >= libres[0]["d_cabeza"] / 2 + 1.0
    if not ok.any():
        raise ValueError("No hay sitio para los tornillos de anclaje: amplía el espacio o indica dónde van")
    C = C[ok]
    ref = aps if aps else [(a[:2], b[:2], r) for a, b, r in segs]
    lejos = np.array([min(_cerca(p, a, b)[1] - r for a, b, r in ref) for p in C])
    Q = np.array([x for a, b, _ in ref for x in (a, b)])
    centro = (Q.min(0) + Q.max(0)) / 2
    largo = Q.max(0) - Q.min(0)
    u = np.array([1.0, 0.0]) if largo[0] >= largo[1] else np.array([0.0, 1.0])
    v = np.array([-u[1], u[0]])
    n = len(libres)
    L = max(float(largo @ np.abs(u)), 40.0)
    lados = {1: [(0, 1)], 2: [(-0.3, 1), (0.3, -1)], 3: [(-0.33, 1), (0.33, 1), (0, -1)], 4: [(-0.3, 1), (0.3, 1), (-0.3, -1), (0.3, -1)]}.get(n)
    if lados is None:
        lados = [((i // 2 + 0.5) / math.ceil(n / 2) - 0.5, 1 if i % 2 else -1) for i in range(n)]
    puestos = []
    for a, (fu, sv) in zip(libres, lados):
        x, y = (C - centro) @ u, (C - centro) @ v
        nota = lejos + 0.8 * np.abs(x - fu * L) + np.where(y * sv > 0, 0.0, 200.0)
        for q in puestos:
            nota = nota + np.where(np.linalg.norm(C - q, axis=1) < 2 * rp + 2, 500.0, 0.0)
        i = int(np.argmin(nota))
        puestos.append(C[i])
        a["pos"] = np.array([C[i][0], C[i][1], 0.0])


# ---------------------------------------------------------------- pieza

def construir(enc, perfil, sis, pr, bocas, ancl, sol, K=None, nudos_con=None, calidad="normal", finura=1.0):
    """Sólidos de un trazado resuelto. K: factor de espesor de cada zona (lo corrige la simulación)."""
    t0 = time.time()
    red, N, d = sol["red"], sol["N"], sol["d"]
    K = K or {}
    E = pr.ejes(red, N, d)
    amin = perfil["angulo_min"]
    c = geo.Constructor(perfil, finura * {"rapida": 1.0, "normal": 0.8, "fina": 0.6}[calidad], nudos_con=nudos_con and (lambda nudos: nudos_con(nudos, finura)))
    alto_pletina = [fab.pletina(float(a["tornillo"][1:]), perfil["pared_min"], donde=a["nombre"]) * K.get("base", 1.0) for a in ancl]
    c.zocalo = max([c.zocalo] + [h + 1.0 for h in alto_pletina])     # las ventanas empiezan por encima de las pletinas
    from .fisica import espesor_por_presion
    esp, gota = [], []
    regla = {}                                               # espesor que pide la presión en cada zona, sin corregir
    for k in range(len(d)):
        t = espesor_por_presion(pr.p_mpa, d[k] / 2, pr.adm, 1.0, donde=f"tramo {k}")
        regla[f"tramo {k}"] = t
        esp.append(fab.pared_fabricable(t * K.get(f"tramo {k}", 1.0), perfil["pared_min"], donde=f"tramo {k}"))
        pts = E[k][0]
        inc = min(inclinacion(_u(b - a)) for a, b in zip(pts[:-1], pts[1:]) if _norma(b - a) > 1e-6)
        gota.append(fab.seccion_canal(inc, d[k], amin, perfil["d_circular_max"], donde=f"tramo {k}") == "gota")
    zonas = [pr.zona_nudo(red, E, d, j)[0] for j in range(red.nudos)]
    aps = apoyos(red, E, d, N, amin)
    # nudos
    tn = []
    for j in range(red.nudos):
        ramas = []
        r_max = 0.0
        for k in [red.padres[j]] + red.hijos[j]:
            pts = E[k][0]
            e = _u(pts[-2] - pts[-1]) if k == red.padres[j] else _u(pts[1] - pts[0])
            r_max = max(r_max, d[k] / 2)
            ramas.append(dict(e=e, r=d[k] / 2, t=esp[k], gota=gota[k], k=k))
        t = espesor_por_presion(pr.p_mpa, r_max, pr.adm, 1.5, donde=f"nudo {j}")
        regla[f"nudo {j}"] = t
        t = fab.pared_fabricable(t * K.get(f"nudo {j}", 1.0), perfil["pared_min"], donde=f"nudo {j}")
        tn.append(t)
        for x in ramas:
            x["tn"] = t
        # un nudo del que todo sube necesita apoyo propio
        pie = None
        if not any(x["e"][2] < 1e-3 for x in ramas):
            pie = max(0.7 * (r_max + t), 3.0)
            z = N[j][2]
            c.fuera(geo.cilindro([N[j][0], N[j][1], 0], [0, 0, 1], pie * 0.97, max(z * 0.5, 1.0)), f"Exterior nudo {j}")
            aps.append((N[j][:2] - [0.5, 0], N[j][:2] + [0.5, 0], pie))
        c.nudo(j, N[j], ramas, zonas[j], 0.8 * (r_max + t), 0.8 * r_max, pie)
    # tramos y bocas
    herr = []
    puertos = {}
    for k, (o, dest) in enumerate(red.tramos):
        pts, R, _ = E[k]
        ini = 0.4 * zonas[o] if o is not None else 0.0
        fin = 0.4 * zonas[dest[1]] if dest[0] == "n" else 0.0
        c.tramo(k, pts, max(R, d[k] / 2 + esp[k] + 0.6), d[k] / 2, esp[k], gota[k], ini, fin)
        if o is None:
            puertos[0] = k
        if dest[0] == "s":
            puertos[1 + dest[1]] = k
    for i, b in enumerate(bocas):
        k = puertos[i]
        pts = E[k][0]
        base = pts[0] if i == 0 else pts[-1]
        cono = _norma(np.asarray(b["pos"], float) - base) - b["prof"]
        herr.append(c.boca(b, d[k] / 2, esp[k], gota[k], cono))
    c.resolver_nudos()
    # base: pletinas de los anclajes hasta lo que ya se apoya en la placa
    situar_anclajes(pr, red, E, d, ancl, aps, sis.tam)
    taladros = []
    if ancl and not aps:
        raise ValueError("No hay nada apoyado en la placa a lo que unir los anclajes: acerca una boca o un tramo a la base")
    for a, h in zip(ancl, alto_pletina):
        p = a["pos"][:2]
        rp = a["d_cabeza"] / 2 + 3.5
        x, y, r = min(aps, key=lambda s: _cerca(p, s[0], s[1])[1] - s[2])
        q, dist = _cerca(p, x, y)
        L = _norma(y - x)
        e = _u(np.append(y - x, 0.0))[:2]
        medio = min(1.25 * rp, max(L / 2, r))
        if L > 2 * medio:                                    # que el frente no se salga del tramo
            s = min(max(float((q - x) @ e), medio), L - medio)
            q = x + s * e
        a_ = _u(np.append(q - p, 0.0))[:2]
        if abs(a_ @ e) > 0.75:                               # casi en línea con el tramo: el frente va cruzado
            e = np.array([-a_[1], a_[0]])
            medio = min(medio, max(r, 0.8 * rp))
        c.fuera(geo.abanico(p, rp, q, e, medio, h) if dist > rp * 0.3 else geo.cilindro([p[0], p[1], 0], [0, 0, 1], rp, h), "Base")
        taladros.append(union.Pieza(geo.cilindro([p[0], p[1], -1.0], [0, 0, 1], a["d_paso"] / 2, h + 1.0 + 200.0), f"Taladro {a['nombre']} {a['tornillo']}"))
    t1 = time.time()
    fuera = union.fundir(c.ext, "unir el exterior")
    dentro = union.fundir(c.int, "unir los canales")
    lo = brep.info(fuera.forma)["min"]
    if lo[2] < -1e-3:                                        # nada por debajo de la placa
        fuera = union.restar(fuera, [union.Pieza(geo.bloque([-500, -500, lo[2] - 5], [sis.tam[0] + 500, sis.tam[1] + 500, 0]), "Base")], "cortar por la placa")
    cuerpo = union.unificar(union.restar(fuera, [dentro]))
    huecos = c.ventanas_libres([x[0:1] for x in E], d, esp)
    if huecos:
        cuerpo = union.restar(cuerpo, huecos, "aligerar las almas")
    t2 = time.time()
    final = union.restar(cuerpo, [x for h in herr for x in h["broca"]] + taladros, "taladrar las bocas y los anclajes")
    final = union.unificar(final)
    impreso = union.fundir([cuerpo] + [h["tapa"] for h in herr if h["tapa"]], "añadir el sobrematerial")
    impreso = union.unificar(union.restar(impreso, [h["piloto"] for h in herr] + taladros, "abrir los pilotos"))
    f = union.ficha(final)
    if f["solidos"] != 1:
        raise union.SinSolido(f"La pieza ha salido en {f['solidos']} trozos en lugar de uno")
    if not f["valido"]:
        raise union.SinSolido("El sólido final no es válido")
    a, b = union.caja(final.forma)
    f["min"], f["max"] = a.tolist(), b.tolist()
    f["se_sale_mm"] = float(max((-a).max(), (b - sis.tam).max(), 0.0))
    return dict(final=final, impreso=impreso, dentro=dentro, ficha=f, ficha_impreso=union.ficha(impreso), nudos=c.fichas, espesores=esp, espesor_nudos=tn, espesor_regla=regla,
                gota=gota, zonas=zonas, pilotos={h["nombre"]: h["d_piloto"] for h in herr}, E=E, tiempos={"nudos_s": round(t1 - t0, 1), "union_s": round(t2 - t1, 1), "acabado_s": round(time.time() - t2, 1)})


def _construir_seguro(cu, nudos_con, hacer):
    """Una superficie de nudo puede caer justo donde la unión con los tramos no da un sólido válido. Se repite con otro tamaño de
    parche y, si los nudos eran de Rhino, al final los hace EVEREST. La forma pedida es siempre la misma."""
    fallo = None
    for con, finura in [(nudos_con, 1.0), (nudos_con, 0.87), (None, 1.0 if nudos_con else 1.15)]:
        try:
            g = hacer(con, finura)
        except union.SinSolido as e:
            fallo = fallo or e
            continue
        if nudos_con and con is None:
            cu.avisa("Los nudos de Rhino no se dejaron unir a los tramos: los ha hecho EVEREST")
        return g
    raise fallo


def disenar(enc, cal=None, K=None, semilla=1, rapido=False, solo=None, sol=None, nudos_con=None, calidad="normal", cuaderno=None):
    """Encargo completo → pieza. Devuelve sólidos en el sistema del encargo (final) y de la placa (impreso)."""
    perfil = fab.perfil(enc["proceso"], enc["material"], enc["maquina"])
    cu = cuaderno or Cuaderno()
    with cu:
        o, motivo = orientar(enc, perfil)
        sis, pr, bocas, ancl = preparar(enc, perfil, o["R"], cal)
    cands = None
    if sol is None:
        cands = tr.resolver(pr, semilla, rapido, solo)
        for i in (0, 7):                                     # antes de rendirse: nudos más cortos y otra semilla
            if cands[0]["castigo"] > 0.3:
                pr.compacto = True
                cands = tr.resolver(pr, semilla + i, False, solo)
        cands[0]["compacto"] = pr.compacto
        sol = cands[0]
        if sol["castigo"] > 0.3:
            m = {}
            pr.castigo(sol["red"], pr.ejes(sol["red"], sol["N"], sol["d"]), sol["d"], m)
            peor = sorted(m.items(), key=lambda x: -x[1])[:3]
            raise ValueError("No hay un recorrido fabricable en ese espacio: " + "; ".join(f"{q} (faltan {v:.0f} mm)" for q, v in peor)
                             + ". Amplía el espacio, separa las bocas o baja el caudal")
    pr.compacto = sol.get("compacto", False)
    pr.fijar_alturas(sol["alturas"])
    with cu:
        g = _construir_seguro(cu, nudos_con, lambda con, finura: construir(enc, perfil, sis, pr, bocas, ancl, sol, K, con, calidad, finura))
        # registro de los números definitivos
        from . import fisica as fis
        fab.rugosidad_equivalente(perfil["rugosidad_um"], perfil["ks_por_ra"])
        fis.tension_admisible(perfil["mat"]["sy"], perfil["mat"]["su"], enc["seguridad"], enc["temperatura_c"], perfil["mat"]["T_max"])
        pr.perdidas(sol["red"], g["E"], sol["d"])
        for k, q in enumerate(sol["red"].q):
            fis.velocidad(q, sol["d"][k], enc["velocidad_max"], donde=f"tramo {k}")
        pr.exceso_areas(sol["red"], sol["d"])
    return dict(pieza=g, sol=sol, candidatos=cands, orientacion={"nombre": o["nombre"], "motivo": motivo}, perfil=perfil, sis=sis, pr=pr,
                bocas=bocas, anclajes=ancl, cuaderno=cu)
