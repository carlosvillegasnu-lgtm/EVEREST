"""El bucle: diseñar, simular la geometría de verdad, corregir las reglas con lo medido y repetir hasta cumplir.

Lo que se corrige no es la forma a mano, sino los números con los que las reglas la generan:
  · reparto de caudal  el CFD da a cada bifurcación su coeficiente z y los diámetros se recalculan
  · resistencia        el FEA da a cada zona su factor de espesor
La pieza sigue siendo paramétrica en cada vuelta y el resultado se puede repetir sin IA.
"""
import json
import math
import os
import time

import numpy as np

from .. import progress
from . import cnc
from . import comprobar as co
from . import fisica as fis
from . import manifold as mf
from . import trazado as tr
from . import union
from .trazado import _u, angulo


# Con esta malla (9-10 celdas por diámetro) y ley de pared, el CFD da en un tubo recto un 16 % menos de rozamiento que la
# correlación de Churchill, igual con pared lisa (−17,5 %) que rugosa (−15,7 %). Medido en pruebas/tubo recto, Re 16.000.
# Al calibrar, al modelo 1D se le aplica ese mismo sesgo: así z recoge solo lo que pasa en los nudos y codos.
SESGO_CFD = -0.16


def _calibra(dis, c, zcal):
    """Coeficientes z de los tramos que acaban en salida para que el modelo 1D dé lo que ha medido el CFD."""
    pr = dis["pr"]
    pr.f_roz = 1.0 + (SESGO_CFD if c["regimen"] != "laminar" else 0.0)
    try:
        return _ajusta_z(dis, c, zcal)
    finally:
        pr.f_roz = 1.0


def _ajusta_z(dis, c, zcal):
    pr, sol = dis["pr"], dis["sol"]
    red, d, E = sol["red"], sol["d"], dis["pieza"]["E"]
    ns = len(dis["bocas"]) - 1
    q = np.array(c["salidas_l_min"]) / 60000
    if ns == 1:
        S = pr.perdidas(red, E, d, None, zcal)
        v = pr.q.sum() / (math.pi * (d[0] / 1000) ** 2 / 4)
        z = zcal.copy()
        ve = pr.q.sum() / (math.pi * (dis["bocas"][0]["d_taladro"] / 2000) ** 2)
        z[0] += (c["perdida_pa"] + pr.rho * ve ** 2 / 2 - S.sum()) / (pr.rho * v * v / 2)
        return z
    qk = np.zeros(len(d))
    for i in range(ns):
        qk[red.camino(i)] += q[i] * pr.q.sum() / q.sum()
    S = pr.perdidas(red, E, d, qk, zcal)
    ve = pr.q.sum() / (math.pi * (dis["bocas"][0]["d_taladro"] / 2000) ** 2)
    total = c["perdida_pa"] + pr.rho * ve ** 2 / 2           # presión total de entrada menos la estática de salida
    z = zcal.copy()
    for i in range(ns):
        cam = red.camino(i)
        k = cam[-1]
        j = red.padres[red.tramos[k][0]]
        v1 = qk[j] / (math.pi * (d[j] / 1000) ** 2 / 4)
        z[k] += (total - S[cam].sum()) / (pr.rho * v1 * v1 / 2)
    return z


def _corrige_espesores(f, g, K, pmin, antes):
    """Factor sobre la regla de espesor de cada zona: sube donde la tensión pasa de la admisible y baja, hasta el mínimo del
    proceso, donde sobra. «antes» guarda espesor y tensión de la vuelta anterior: con dos medidas se sabe cuánto responde cada
    zona (junto a un nudo la tensión baja mucho menos que 1/t) y la corrección no se queda corta."""
    K, cambia = dict(K), False
    adm = f["sigma_adm_mpa"]
    for z, v in f["zonas"].items():
        if not z.startswith(("tramo", "nudo")):
            continue
        s = v["p999"] / (0.95 * adm)
        t = (g["espesores"] if z.startswith("tramo") else g["espesor_nudos"])[int(z.split()[1])]
        m = 1 / 0.9                                          # σ ∝ t^−m; de partida, casi como en un tubo a presión
        if z in antes and t > 1.03 * antes[z][0]:
            m = min(max(math.log(antes[z][1] / v["p999"]) / math.log(t / antes[z][0]), 0.35), m)
        antes[z] = (t, v["p999"])
        if s > 1.0:
            n = t * min(s ** (1 / m), 1.7)
        elif s < 0.8 and t > pmin * 1.02:
            n = max(t * max(s ** 0.6, 0.8), pmin)
        else:
            continue
        K[z] = float(n / g["espesor_regla"][z])
        cambia = True
    b = f["zonas"].get("base")
    if b and b["p999"] > adm:
        K["base"] = float(K.get("base", 1.0) * min((b["p999"] / (0.95 * adm)) ** 0.5, 1.5))
        cambia = True
    return K, cambia


def _falta(e, enc):
    """Cuánto se aleja una vuelta de cumplirlo todo (0 = cumple)."""
    s = 0.0 if e["fabricacion_cumple"] else 1.0
    if "tension_mpa" in e:
        s += 5 * max(0.0, e["tension_mpa"] / e["sigma_adm_mpa"] - 1)
    if "reparto" in e:
        s += max(0.0, e["desviacion_reparto_pct"] / enc["reparto_tol_pct"] - 1)
        if enc["perdida_max_bar"]:
            s += 5 * max(0.0, e["perdida_pa"] / 1e5 / enc["perdida_max_bar"] - 1)
    return s


def disenar(enc, **k):
    """La familia de geometría la decide el proceso, no se convierte una en otra."""
    return cnc.disenar(enc, **k) if enc["proceso"] == "cnc" else mf.disenar(enc, **k)


def optimizar(enc, carpeta, vueltas=4, con_cfd=True, con_fea=True, calidad="normal", nudos_con=None, aviso=None):
    """Del encargo a la pieza comprobada. Devuelve el último diseño, el historial y si cumple."""
    os.makedirs(carpeta, exist_ok=True)
    aviso = aviso or (lambda t, p: progress.report(t, p))
    from .. import foam
    con_cfd = con_cfd and bool(foam.available())
    hist, K, zcal, sol, antes = [], {}, None, None, {}
    mejor = cands = c = None
    vol_c, d_c, v_c, avisos = 1.0, None, 0, []
    t0 = time.time()
    for v in range(1, vueltas + 1):
        paso = (v - 1) / vueltas
        aviso(f"Vuelta {v}: generar la pieza", paso + 0.02)
        dis = disenar(enc, K=K, sol=sol, nudos_con=nudos_con, calidad=calidad)
        sol, pr = dis["sol"], dis["pr"]
        cands = cands or dis["candidatos"]
        if zcal is None:
            zcal = np.zeros(len(sol["d"]))
        im = co.fabricacion(dis, enc)
        aviso(f"Vuelta {v}: resistencia (FEA)", paso + 0.3 / vueltas)
        f = co.fea(dis, enc, carpeta, nombre=f"fea{v}") if con_fea else None
        aviso(f"Vuelta {v}: caudales (CFD)", paso + 0.6 / vueltas)
        vol = union.volumen(dis["pieza"]["dentro"].forma)
        if c is None or abs(vol / vol_c - 1) > 1e-3 or not np.allclose(d_c, sol["d"]):     # si solo han cambiado las paredes, el CFD vale
            c = co.cfd(dis, enc, carpeta, nombre=f"cfd{v}") if con_cfd else None
            vol_c, d_c, v_c = vol, sol["d"], v
        obj = pr.q / pr.q.sum()
        x1d, p1d = tr.reparto(pr, sol["red"], dis["pieza"]["E"], sol["d"], zcal)
        e = {"vuelta": v, "diametros_mm": sol["d"].tolist(), "espesores_mm": [float(t) for t in dis["pieza"]["espesores"]],
             "espesor_nudos_mm": [float(t) for t in dis["pieza"]["espesor_nudos"]], "volumen_mm3": dis["pieza"]["ficha"]["volumen_mm3"],
             "masa_g": dis["pieza"]["ficha"]["volumen_mm3"] / 1000 * dis["perfil"]["mat"]["rho"], "modelo_1d": {"reparto": x1d.tolist(), "perdida_pa": p1d},
             "fabricacion_cumple": im["cumple"], "voladizo_mm2": im["voladizo_mm2"], "pared_min_mm": im["pared_min_real_mm"]}
        if f:
            e.update(tension_mpa=f["peor_mpa"], tension_zona=f["peor_zona"], sigma_adm_mpa=f["sigma_adm_mpa"], resistencia_cumple=f["cumple"])
        if c:
            desv = float(np.abs(np.array(c["reparto"]) / obj - 1).max() * 100) if len(obj) > 1 else 0.0
            pmax = enc["perdida_max_bar"]
            e.update(reparto=c["reparto"], desviacion_reparto_pct=desv, perdida_pa=c["perdida_pa"], reparto_cumple=desv <= enc["reparto_tol_pct"],
                     perdida_cumple=pmax is None or c["perdida_pa"] / 1e5 <= pmax, cfd_estable=c["converge"], cfd_de_vuelta=v_c)
        e["segundos"] = round(time.time() - t0, 1)
        hist.append(e)
        bien = im["cumple"] and e.get("resistencia_cumple", True) and e.get("reparto_cumple", True) and e.get("perdida_cumple", True)
        e["cumple"] = bool(bien)
        with open(os.path.join(carpeta, "historial.json"), "w", encoding="utf-8") as h:
            json.dump(hist, h, ensure_ascii=False, indent=1, default=float)
        falta = _falta(e, enc)
        if mejor is None or bien or falta < mejor[0]:
            mejor = (falta, v, dis, f, c, im, zcal, K, v_c)
        if bien or v == vueltas:
            break
        cambia = False
        if f:
            K, cambia = _corrige_espesores(f, dis["pieza"], K, dis["perfil"]["pared_min"], antes)
        if c and not (e["reparto_cumple"] and e["perdida_cumple"]):
            zcal = _calibra(dis, c, zcal)
            d = dis.get("reequilibra", lambda *a: tr.equilibrar(pr, *a, cerca=3.0))(sol["red"], sol["N"], sol["d"], zcal)
            r = tr.evaluar(pr, sol["red"], sol["N"], d, zcal)
            if r["castigo"] < 0.3 and not np.allclose(d, sol["d"]):
                sol = {**sol, "d": d, **r}
                cambia = True
            if r["desequilibrio"] > enc["reparto_tol_pct"]:
                avisos = [f"Con este trazado el reparto no baja del {r['desequilibrio']:.0f} % de desvío: " + "; ".join(tr.limitados(pr, sol["red"], d))]
        if not cambia:
            break
    _, v, dis, f, c, im, zcal, K, v_c = mejor                     # si ninguna cumple del todo, la que menos se aleja
    sol = dis["sol"]
    x1d, p1d = tr.reparto(dis["pr"], sol["red"], dis["pieza"]["E"], dis["sol"]["d"], _calibra(dis, c, zcal)) if c else tr.reparto(dis["pr"], sol["red"], dis["pieza"]["E"], dis["sol"]["d"], zcal)
    hist[v - 1]["perdida_corregida_pa"] = p1d                   # la del CFD con el rozamiento sin sesgo
    return {"diseno": dis, "candidatos": cands, "historial": hist, "vuelta": v, "cumple": hist[v - 1]["cumple"], "fea": f, "cfd": c, "impresion": im, "avisos": [] if hist[v - 1]["cumple"] else avisos, "cfd_de_vuelta": v_c, "zcal": zcal.tolist(), "K": K}

