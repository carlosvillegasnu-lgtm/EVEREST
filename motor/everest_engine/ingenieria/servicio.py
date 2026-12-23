"""Las órdenes que ve el resto de EVEREST: leer un encargo, enseñarlo dibujado, generar la pieza y dejar los ficheros."""
import json
import os
import shutil
import struct
import time

import numpy as np

from .. import brep, progress
from . import bucle, croquis, encargo, fabricacion, informe, reglas, rhino, union


VERSION = 1             # súbela cuando cambien las reglas o la geometría: los resultados guardados dejan de valer


def leer(a):
    """Texto y, o, datos sueltos → lo que EVEREST ha entendido, para que se confirme antes de generar.
    Los datos (de un croquis leído, de la pantalla o de una versión anterior) mandan sobre el texto."""
    datos, leido = ({}, [])
    if (a.get("texto") or "").strip():
        datos, leido = encargo.desde_texto(a["texto"])
    datos = _mezcla(datos, a.get("datos") or {})
    if not datos:
        raise ValueError("Escribe qué pieza necesitas: fluido, caudal, presión, entradas, salidas y espacio disponible")
    enc = encargo.completar(datos)
    return {"encargo": enc, "datos": datos, "leido": leido, "supuestos": enc["supuestos"], "resumen": croquis.resumen(enc), "croquis": croquis.svg(enc)}


def _mezcla(a, b):
    r = dict(a)
    for k, v in b.items():
        r[k] = _mezcla(r[k], v) if isinstance(v, dict) and isinstance(r.get(k), dict) else v
    return r


CLASES = {"Exterior": 0, "Base": 0, "Cara": 1, "Taladro": 1, "Rosca": 1, "Canal": 2, "Nudo": 3}


def malla_visor(p, ruta, nurbs):
    """EVV1: n, vértices y normales (float32, 9 por triángulo) y clase de cada triángulo. La clase 4 es canal de nudo (NURBS)."""
    T, N, I, nom = union.teselar(p, 0.04, 0.2)
    c = np.array([4 if str(n).startswith("Canal nudo") and nurbs else CLASES.get(str(n).split(" ")[0], 0) for n in nom], np.uint8)[I]
    with open(ruta, "wb") as f:
        f.write(b"EVV1" + struct.pack("<I", len(T)) + np.asarray(T, "<f4").tobytes() + np.asarray(N, "<f4").tobytes() + c.tobytes())
    return len(T)


def generar(a):
    """Encargo confirmado → pieza simulada y corregida, con su STEP, el STEP para imprimir, el informe y el historial."""
    t0 = time.time()
    enc = a.get("encargo")
    if enc is None:                                          # desde el nodo: texto y datos, sin pasar por la pantalla
        enc = leer(a)["encargo"]
    elif "supuestos" not in enc:
        enc = encargo.completar(enc)
    carpeta = a["carpeta"]
    os.makedirs(carpeta, exist_ok=True)
    trabajo = os.path.join(carpeta, "calculo")
    quien = a.get("nudos") or enc.get("nudos") or "everest"
    con, nota_rhino = None, None
    if quien in ("rhino", "auto") and enc["proceso"] != "cnc":
        if rhino.ejecutable():
            con = rhino.nudos_con
        elif quien == "rhino":
            nota_rhino = "Se pidió convertir los nudos con Rhino, pero no está en este equipo: los ha hecho EVEREST"
    fuerza = a.get("simular", True)
    opciones = {"vueltas": int(a.get("vueltas", 4)) if fuerza else 0, "nudos": quien}
    ya = _previo(a.get("previo"), enc, opciones)
    if ya:
        return ya
    r = bucle.optimizar(enc, trabajo, vueltas=int(a.get("vueltas", 4)) if fuerza else 1, con_cfd=fuerza and a.get("cfd", True), con_fea=fuerza and a.get("fea", True),
                        calidad=a.get("calidad", "normal"), nudos_con=con)
    dis = r["diseno"]
    g, sis = dis["pieza"], dis["sis"]
    progress.report("Escribir STEP e informe", 0.97)
    final = _vuelve(sis, g["final"])
    nombre = "".join(c if c.isalnum() or c in "-_" else "_" for c in enc["nombre"]) or "pieza"
    paso = union.a_step(final, os.path.join(carpeta, f"{nombre}.stp"), enc["nombre"])
    comprobado = union.relee(paso, union.volumen(final.forma))
    if comprobado["solidos"] != 1 or not comprobado["valido"] or comprobado["error_volumen_pct"] > 0.05:
        raise ValueError(f"El STEP escrito no se lee igual que la pieza: {comprobado}")
    ficheros = {"step": paso, "brep": brep.save(final.forma, os.path.join(carpeta, f"{nombre}.brep"))}
    if "bloque" not in g:
        ficheros["step_impresion"] = union.a_step(g["impreso"], os.path.join(carpeta, f"{nombre}_para_imprimir.stp"), enc["nombre"] + " con sobrematerial")
    triangulos = malla_visor(final, os.path.join(carpeta, "visor.bin"), bool(g["nudos"]))
    recorrido = _recorrido(sis, g["E"], dis["sol"]["d"])
    g["ficha"]["min"], g["ficha"]["max"] = (x.tolist() for x in union.caja(final.forma))    # en el sistema del encargo
    d = _resultado(enc, r, comprobado, recorrido)
    if nota_rhino:
        d["avisos"].append(nota_rhino)
    d["opciones"], d["version"] = opciones, VERSION
    d["triangulos"], d["segundos"] = triangulos, round(time.time() - t0, 1)
    ficheros["informe"] = os.path.join(carpeta, "informe.html")
    with open(ficheros["informe"], "w", encoding="utf-8") as f:
        f.write(informe.html_de(enc, d, recorrido))
    d["ficheros"] = {k: os.path.basename(v) for k, v in ficheros.items()}
    d["carpeta"] = carpeta
    with open(os.path.join(carpeta, "encargo.json"), "w", encoding="utf-8") as f:
        json.dump(enc, f, ensure_ascii=False, indent=1)
    informe.guarda_json(os.path.join(carpeta, "resultado.json"), d)
    if not a.get("guardar_calculo", False):                  # mallas y campos intermedios: decenas de MB
        for x in ("fea", "cfd"):
            for ext in ("vtu", "evf"):
                m = r[x] and os.path.join(trabajo, f"{x}{r['vuelta'] if x == 'fea' else r['cfd_de_vuelta']}.{ext}")
                if m and os.path.exists(m):
                    shutil.move(m, os.path.join(carpeta, f"{x}.{ext}"))
        shutil.rmtree(trabajo, ignore_errors=True)
    with open(os.path.join(carpeta, "resultado.json"), encoding="utf-8") as f:
        return json.load(f)


def _previo(carpeta, enc, opciones):
    """Un resultado ya calculado del mismo encargo, con las mismas opciones y la misma versión de las reglas."""
    try:
        with open(os.path.join(carpeta or "", "encargo.json"), encoding="utf-8") as f:
            if json.load(f) != json.loads(json.dumps(enc)):
                return None
        with open(os.path.join(carpeta, "resultado.json"), encoding="utf-8") as f:
            d = json.load(f)
    except (OSError, ValueError):
        return None
    if d.get("opciones") != opciones or d.get("version") != VERSION or not os.path.exists(os.path.join(carpeta, d["ficheros"]["brep"])):
        return None
    return {**d, "carpeta": carpeta}


def _vuelve(sis, p):
    """La pieza en el sistema del encargo, con los nombres de sus caras."""
    q = sis.vuelve(p.forma)
    return union.Pieza(q, {hash(b): p.nombre(a) for a, b in zip(brep.faces(p.forma), brep.faces(q))})


def _recorrido(sis, E, d):
    R, t = sis.R.T, sis.t
    return [{"puntos": [(R @ (np.asarray(x, float) - t)).round(3).tolist() for x in e[0]], "d": float(d[k])} for k, e in enumerate(E)]


def _resultado(enc, r, comprobado, recorrido):
    dis = r["diseno"]
    g, perfil, h = dis["pieza"], dis["perfil"], r["historial"][r["vuelta"] - 1]
    f, c, im = r["fea"], r["cfd"], r["impresion"]
    est = []
    if f:
        est.append((f"Tensión máxima ({f['peor_zona']})", f"{f['peor_mpa']:.0f} MPa, admisible {f['sigma_adm_mpa']:.0f} MPa", f["cumple"]))
    else:
        est.append(("Resistencia", "calculada por fórmula, sin FEA", None))
    if c and len(enc["salidas"]) > 1:
        duda = f" (±{h['incertidumbre_reparto_pct']:.1f} entre mallas)" if h.get("incertidumbre_reparto_pct") is not None else ""
        est.append(("Reparto de caudal", f"se desvía un {h['desviacion_reparto_pct']:.1f} %{duda}, permitido {enc['reparto_tol_pct']:g} %", h["reparto_cumple"]))
    if c:
        lim = enc["perdida_max_bar"]
        est.append(("Pérdida de carga", f"{h['perdida_corregida_pa'] / 1e5:.3f} bar" + (f", máximo {lim:g} bar" if lim else ""), h["perdida_cumple"] if lim else "sin límite"))
    else:
        est.append(("Reparto y pérdida", f"solo modelo 1D: {h['modelo_1d']['perdida_pa'] / 1e5:.3f} bar", None))
    if im["tipo"] == "mecanizado":
        est.append(("Mecanizado", f"{im['amarres']} direcciones de taladrado, {im['tapones']} tapones, pared mínima {im['pared_min_real_mm']:.1f} mm", im["cumple"]))
    else:
        est.append(("Impresión sin soportes internos", f"{im['voladizo_mm2']:.0f} mm² en voladizo, pared mínima {im['pared_min_real_mm']:.2f} mm", im["cumple"]))
    fuera = g["ficha"].get("se_sale_mm", 0.0)
    est.append(("Dentro del espacio pedido", "sí" if fuera <= fabricacion.TOLERANCIA_ESPACIO else f"se sale {fuera:.1f} mm", fuera <= fabricacion.TOLERANCIA_ESPACIO))
    est.append(("STEP", f"1 sólido, {comprobado['caras']} caras; al releerlo el volumen cambia un {comprobado['error_volumen_pct']:.4f} %", True))
    avisos = list(r["avisos"]) + list(dis["cuaderno"].avisos) + [f"{n['nombre']}: {n['aviso']}" for n in g["nudos"] if n.get("aviso")] + (c or {}).get("avisos", [])
    if not r["cumple"]:
        avisos.insert(0, f"Tras {len(r['historial'])} {'vuelta' if len(r['historial']) == 1 else 'vueltas'} no se cumple todo. Se entrega la vuelta {r['vuelta']}, la que menos se aleja")
    sin = informe.sin_comprobar(enc["proceso"])
    if not c:
        sin.insert(0, "Reparto de caudal y pérdida con CFD: no se ha ejecutado (falta OpenFOAM o se pidió sin simular).")
    if not f:
        sin.insert(0, "Resistencia con FEA: no se ha ejecutado.")
    pf = [(k, perfil[k] if not isinstance(perfil[k], tuple) else " × ".join(f"{x:g}" for x in perfil[k]), perfil["fuentes"].get(k, ""))
          for k in perfil if k not in ("fuentes", "mat", "proceso", "material", "nombre") and perfil[k] is not None and perfil["fuentes"].get(k)]
    pf += [(f"material: {k}", v, perfil["mat"].get("fuente", "")) for k, v in perfil["mat"].items() if k not in ("nombre", "fuente")]
    return {"nombre": enc["nombre"], "cumple": bool(r["cumple"]), "vuelta": r["vuelta"], "estado": est, "avisos": avisos, "sin_comprobar": sin,
            "topologia": dis["sol"]["nombre"], "orientacion": dis["orientacion"], "candidatos": [{"nombre": x["nombre"], "perdida_pa": x["perdida"], "masa_g": x["masa"], "castigo": x["castigo"], "elegido": x is dis["sol"] or x["nombre"] == dis["sol"]["nombre"]}
                                                                                                  for x in (r.get("candidatos") or dis["candidatos"] or [])],
            "ficha": g["ficha"], "nudos": g["nudos"], "diametros_mm": [float(x) for x in dis["sol"]["d"]], "espesores_mm": [float(x) for x in g["espesores"]],
            "masa_g": g["ficha"]["volumen_mm3"] / 1000 * perfil["mat"]["rho"], "historial": r["historial"], "fea": f and {k: v for k, v in f.items() if k not in ("vtu", "campo")},
            "cfd": c and {k: v for k, v in c.items() if k not in ("vtu", "campo", "historial")}, "impresion": im, "step": comprobado, "taladros": g.get("taladros"),
            "recorrido": recorrido, "reglas": dis["cuaderno"].valores(), "perfil": pf, "zcal": r["zcal"], "K": r["K"]}


def capacidades(a=None):
    from .. import foam
    from .fabricacion import MATERIALES, PROCESOS
    from .encargo import FLUIDOS
    exe = rhino.ejecutable()
    return {"openfoam": bool(foam.available()), "rhino": exe or "", "procesos": {k: v["nombre"] for k, v in PROCESOS.items()},
            "materiales": {k: v["nombre"] for k, v in MATERIALES.items()}, "fluidos": {k: v["nombre"] for k, v in FLUIDOS.items()}}


def grasshopper(a):
    """Recalcula una definición .gh con Rhino en segundo plano. Devuelve números, textos y sólidos; el sólido elegido, como B-rep."""
    os.makedirs(a["carpeta"], exist_ok=True)
    r = rhino.pide("gh", {"archivo": os.path.abspath(a["archivo"]), "entradas": a.get("entradas") or {}, "salidas": a["salidas"], "carpeta": os.path.abspath(a["carpeta"])})
    if r["errores"]:
        raise ValueError("Grasshopper: " + "; ".join(r["errores"][:4]))
    return r


ORDENES = {"encargo.leer": leer, "encargo.generar": generar, "encargo.capacidades": capacidades, "encargo.reglas": lambda a: {"reglas": reglas.catalogo()},
           "rhino.gh_leer": lambda a: rhino.pide("gh.leer", {"archivo": os.path.abspath(a["archivo"])}), "rhino.gh": grasshopper}
