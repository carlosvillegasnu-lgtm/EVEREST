"""Comprobaciones sobre la geometría que se va a fabricar: resistencia (FEA), caudales (CFD) e impresión (voladizos y paredes)."""
import math
import os
import struct

import numpy as np

from .. import brep, study
from . import fabricacion as fab
from . import fisica as fis
from . import geometria as geo
from . import union
from .trazado import _u


def _evs1(ruta, T):
    T = np.asarray(T, np.float32)
    with open(ruta, "wb") as f:
        f.write(b"EVS1" + struct.pack("<I", len(T)) + T.reshape(-1, 9).tobytes())
    return ruta


def _parte(T, l):
    """Bisecciona los triángulos largos hasta que ningún lado pasa de l: la búsqueda de caras de la malla es local."""
    T = np.asarray(T, float)
    hechos = []
    while len(T):
        L = np.linalg.norm(T - np.roll(T, -1, axis=1), axis=2)
        k = L.argmax(1)
        ok = L[np.arange(len(T)), k] <= l
        hechos.append(T[ok])
        T, k = T[~ok], k[~ok]
        if len(T):
            i = np.arange(len(T))
            a, b, c = T[i, k], T[i, (k + 1) % 3], T[i, (k + 2) % 3]
            m = (a + b) / 2
            T = np.concatenate([np.stack([a, m, c], 1), np.stack([m, b, c], 1)])
    return np.concatenate(hechos)


def _stl(ruta, T):
    n = np.cross(T[:, 1] - T[:, 0], T[:, 2] - T[:, 0])
    n /= np.maximum(np.linalg.norm(n, axis=1), 1e-30)[:, None]
    r = np.zeros(len(T), dtype=np.dtype([("n", "<f4", 3), ("v", "<f4", 9), ("a", "<u2")]))
    r["n"], r["v"] = n, T.reshape(-1, 9)
    with open(ruta, "wb") as f:
        f.write(b"\0" * 80 + struct.pack("<I", len(T)) + r.tobytes())
    return ruta


# ---------------------------------------------------------------- zonas

def _dist_seg(P, a, b):
    e = b - a
    s = np.clip((P - a) @ e / max(float(e @ e), 1e-12), 0, 1)
    return np.linalg.norm(P - a - s[:, None] * e, axis=1)


def zonas(P, dis):
    """Zona del diseño (tramo, nudo, boca, base) a la que pertenece cada punto, en el sistema de la placa."""
    g, sol, bocas = dis["pieza"], dis["sol"], dis["bocas"]
    red, N, d = sol["red"], sol["N"], sol["d"]
    nombres, D = [], []
    for k in range(len(d)):
        pts = g["E"][k][0]
        x = np.min([_dist_seg(P, a, b) for a, b in zip(pts[:-1], pts[1:])], axis=0)
        nombres.append(f"tramo {k}")
        D.append(np.maximum(x - d[k] / 2 - g["espesores"][k], 0))
    for j in range(red.nudos):                               # cerca del nudo manda el nudo
        nombres.append(f"nudo {j}")
        L = 0.42 * g["zonas"][j]
        x = np.linalg.norm(P - N[j], axis=1)
        D.append(np.where(x < L, -1.0, x))
    for b in bocas:
        nombres.append(f"boca {b['nombre']}")
        n = np.asarray(b["dir"], float)
        a = np.asarray(b["pos"], float)
        s = (a - P) @ n
        r = np.linalg.norm(P - a + s[:, None] * n, axis=1)
        dentro = (s < b["prof"] + b["d_boca"] / 4) & (s > -2) & (r < b["d_boca"] / 2 + 0.5)
        D.append(np.where(dentro, -2.0, 1e6))
    D = np.array(D)
    i = D.argmin(0)
    z = np.array(nombres, dtype=object)[i]
    lejos = D.min(0) > 0.8
    z[lejos] = "base"
    return z


# ---------------------------------------------------------------- FEA

def fea(dis, enc, carpeta, h=None, nombre="fea"):
    """Presión de diseño en todas las caras mojadas, empuje de los racores en las roscas y anclajes fijos."""
    os.makedirs(carpeta, exist_ok=True)
    g, perfil, bocas = dis["pieza"], dis["perfil"], dis["bocas"]
    T, _, I, nom = union.teselar(g["final"], 0.03, 0.2)
    nom = np.array(nom, dtype=object)
    p = enc["presion_bar"] / 10
    conds = []

    def cond(id, nombre_, kind, sel, value, vector=None):
        m = sel[I]
        if not m.any():
            raise ValueError(f"FEA: no se encuentran las caras de «{nombre_}»")
        conds.append({"id": id, "name": nombre_, "kind": kind, "tris": _evs1(os.path.join(carpeta, f"{nombre}_{id}.evs"), _parte(T[m], 2.5)), "value": value, "vector": vector})
    empieza = lambda *a: np.array([str(n).startswith(a) for n in nom])
    cond("p", "Presión interior", "presion", empieza("Canal", "Rosca"), p)
    for i, b in enumerate(bocas):                            # el fluido empuja el racor hacia fuera y el racor tira de la rosca
        F = p * math.pi * (b["d_taladro"] / 2) ** 2
        sel = np.array([str(n) == f"Rosca {b['nombre']} {b['rosca']}" for n in nom])
        cond(f"r{i}", f"Empuje en {b['nombre']}", "fuerza", sel, F, (np.asarray(b["dir"], float) * F).tolist())
    for i, b in enumerate(g.get("tapones", [])):
        F = p * math.pi * (b["d_taladro"] / 2) ** 2
        cond(f"t{i}", f"Empuje en {b['nombre']}", "fuerza", np.array([str(n) == f"Rosca {b['nombre']} {b['rosca']}" for n in nom]), F, (np.asarray(b["dir"], float) * F).tolist())
    if dis["anclajes"]:
        cond("a", "Anclajes", "fijo", empieza("Taladro"), 0.0)
    else:
        cond("a", "Entrada sujeta", "fijo", np.array([str(n).startswith("Exterior Entrada") for n in nom]), 0.0)
    ruta = brep.save(g["final"].forma, os.path.join(carpeta, f"{nombre}.brep"))
    t_min = min(g["espesores"])
    h = h or min(max(2.0 * t_min, 2.0), 4.0)
    mat = perfil["mat"]
    a = dict(mesh={"kind": "brep", "brep": ruta, "h": h, "round_by": 14, "h_min": 0.35 * h, "algorithm": 10}, E=mat["E"], nu=mat["nu"], rho=mat["rho"] * 1e-6, conditions=conds,
             cases=[{"name": "presion", "weight": 1.0, "conditions": [c["id"] for c in conds]}], vtu=os.path.join(carpeta, f"{nombre}.vtu"), field=os.path.join(carpeta, f"{nombre}.evf"))
    a["yield"] = mat["sy"]
    r = study.static(a)
    import meshio
    m = meshio.read(a["vtu"])
    P, vm = np.asarray(m.points), np.asarray(m.point_data["von_mises"]).ravel()
    vol = _volumen_nodal(m, P)
    z = zonas(P, dis)
    # junto a un anclaje rígido la tensión no converge (borde de un apoyo ideal): se deja fuera y se dice
    ok = np.ones(len(P), bool)
    for x in dis["anclajes"]:
        ok &= np.linalg.norm(P[:, :2] - np.asarray(x["pos"])[:2], axis=1) > x["d_paso"] / 2 + 1.5
    por_zona = {}
    for n in sorted(set(z.tolist())):
        s = (z == n) & ok
        if s.sum() < 10:
            continue
        por_zona[n] = {"max": float(vm[s].max()), "p99": _percentil(vm[s], vol[s], 0.99), "p999": _percentil(vm[s], vol[s], 0.999)}
    adm = dis["pr"].adm
    peor = max(por_zona.items(), key=lambda x: x[1]["p999"])
    c = r["cases"][0]
    return {"sigma_adm_mpa": adm, "zonas": por_zona, "peor_zona": peor[0], "peor_mpa": peor[1]["p999"], "max_mpa": max(v["max"] for v in por_zona.values()),
            "max_total_mpa": c["max_von_mises_mpa"], "seguridad": mat["sy"] / max(peor[1]["p999"], 1e-9), "cumple": peor[1]["p999"] <= adm * 1.0001,
            "desplazamiento_mm": c["max_displacement_mm"], "error_equilibrio_pct": c["reaction_error_pct"], "h_mm": h,
            "elementos": r["solver_card"]["elements"], "gdl": r["solver_card"]["dofs"], "calidad_min": r["solver_card"].get("quality_min"),
            "vtu": a["vtu"], "campo": a["field"]}


def _volumen_nodal(m, P):
    v = np.zeros(len(P))
    for b in m.cells:
        if b.type.startswith("tetra"):
            q = b.data[:, :4]
            w = np.abs(np.einsum("ij,ij->i", P[q[:, 1]] - P[q[:, 0]], np.cross(P[q[:, 2]] - P[q[:, 0]], P[q[:, 3]] - P[q[:, 0]]))) / 6
            for k in range(4):
                np.add.at(v, q[:, k], w / 4)
    return np.maximum(v, 1e-12)


def _percentil(x, w, q):
    """Percentil ponderado por volumen: el 99,9 % deja fuera el pico de una arista viva, que depende de la malla."""
    o = np.argsort(x)
    c = np.cumsum(w[o])
    return float(x[o][min(np.searchsorted(c, q * c[-1]), len(x) - 1)])


# ---------------------------------------------------------------- CFD

def fluido(dis):
    """Volumen mojado hasta las bocas (B-rep), con las tapas de entrada y salidas nombradas."""
    ps = [dis["pieza"]["dentro"]]
    for b in dis["bocas"]:
        n = np.asarray(b["dir"], float)
        ps.append(union.Pieza(geo.cilindro(np.asarray(b["pos"], float), -n, b["d_taladro"] / 2, b["prof"] + 0.01), f"Boca {b['nombre']}"))
    f = union.fundir(ps, "cerrar el volumen de fluido")
    tp = [union.Pieza(geo.cilindro(np.asarray(b["pos"], float) + np.asarray(b["dir"]), -np.asarray(b["dir"], float), b["d_taladro"] / 2 + 0.05, 0.9 * b["prof"] + 1), b["nombre"])
          for b in dis["pieza"].get("tapones", [])]
    if tp:                                                   # el tapón ocupa su rosca
        f = union.restar(f, tp, "poner los tapones")
    s = union.solidos(f.forma)
    if len(s) != 1:
        raise ValueError(f"El volumen de fluido ha salido en {len(s)} trozos")
    return f


def cfd(dis, enc, carpeta, h=None, iteraciones=350, nombre="cfd"):
    """Caudal que sale por cada boca si todas descargan a la misma presión, y pérdida de carga. OpenFOAM, k-ω SST con pared rugosa."""
    from .. import foam
    if not foam.available():
        return None
    os.makedirs(carpeta, exist_ok=True)
    pr, sol, bocas = dis["pr"], dis["sol"], dis["bocas"]
    f = fluido(dis)
    T, _, I, nom = union.teselar(f, 0.03, 0.2)
    d_min = float(min(sol["d"]))
    h = h or max(d_min / 11.0, 2.4 * pr.ks, 0.25)           # la ley de pared rugosa pide y ≥ ks en la primera celda
    Q = enc["caudal_l_min"]
    conds = []
    cen, nor = T.mean(1), np.cross(T[:, 1] - T[:, 0], T[:, 2] - T[:, 0])
    nor /= np.maximum(np.linalg.norm(nor, axis=1), 1e-30)[:, None]
    for i, b in enumerate(bocas):
        n, p = np.asarray(b["dir"], float), np.asarray(b["pos"], float)
        m = (np.abs((cen - p) @ n) < 0.05) & (nor @ n > 0.99) & (np.linalg.norm(cen - p, axis=1) < b["d_taladro"] / 2)
        conds.append({"name": b["nombre"], "kind": "entrada" if i == 0 else "salida", "tris": _evs1(os.path.join(carpeta, f"{nombre}_{i}.evs"), T[m]),
                      "dir": "caudal" if i == 0 else "", "value": Q if i == 0 else 0.0})
    b = bocas[0]
    dentro = np.asarray(b["pos"], float) - np.asarray(b["dir"], float) * b["prof"] * 0.63 + np.array([0.013, 0.017, 0.011])
    np.save(os.path.join(carpeta, f"{nombre}_occ.npy"), np.ones((1, 1, 1), bool))
    re = pr.rho * Q / 60000 / (math.pi * (d_min / 1000) ** 2 / 4) / (len(bocas) - 1) * d_min / 1000 / pr.mu
    regimen = "laminar" if re < 2300 else "k-omega SST"
    r = foam.study(dict(fluid_rho=pr.rho, fluid_mu=pr.mu, h=h, work=os.path.join(carpeta, nombre), stl=_stl(os.path.join(carpeta, f"{nombre}.stl"), T),
                        fluid=os.path.join(carpeta, f"{nombre}_occ.npy"), origin=(dentro - h / 2).tolist(), min_mm=T.reshape(-1, 3).min(0).tolist(),
                        max_mm=T.reshape(-1, 3).max(0).tolist(), conditions=conds, turbulence="laminar" if regimen == "laminar" else "kOmegaSST",
                        roughness_ks_mm=pr.ks if regimen != "laminar" else 0.0, iterations=iteraciones, monitor=True, background_level=2,
                        vtu=os.path.join(carpeta, f"{nombre}.vtu"), field=os.path.join(carpeta, f"{nombre}.evf")))
    q = np.array([x["flow_l_min"] for x in r["outlets"]])
    s, his = r["solver_card"], r.get("history") or {}
    # lo que importa es que caudales y pérdida ya no cambien, aunque los residuos no lleguen a su objetivo
    var = max(his.get("flow_change_pct", 100.0), his.get("pressure_change_pct") or 0.0)
    if var < 2.0:                                            # con residuos que oscilan, la media de la ventana final es el valor
        q = np.array([np.mean(his["flows_l_min"][b["nombre"]]) for b in bocas[1:]])
    return {"salidas_l_min": q.tolist(), "reparto": (q / q.sum()).tolist(), "perdida_pa": float(r["pressure_drop_pa"]), "v_max": r["max_velocity_m_s"],
            "error_masa_pct": s["mass_balance_pct"], "celdas": s["elements"], "h_mm": h, "iteraciones": s["iterations"], "converge": bool(s["converged"] or var < 2.0), "variacion_final_pct": var, "historial": his,
            "regimen": regimen, "reynolds_min": re, "avisos": [] if var < 2.0 else r["warnings"], "vtu": os.path.join(carpeta, f"{nombre}.vtu"), "campo": os.path.join(carpeta, f"{nombre}.evf")}


def sesgo_rozamiento(dis, h, carpeta):
    """Tubo recto de control: con la misma celda, rugosidad, caudal y diámetro de una rama, cuánto se separa el rozamiento del CFD de
    la correlación de Churchill (−0,14 = un 14 % menos). Dos largos, y se restan, para quitar el efecto de la entrada."""
    from .. import foam
    pr, sol = dis["pr"], dis["sol"]
    ns = len(dis["bocas"]) - 1
    d, q = float(np.median([sol["d"][sol["red"].camino(i)[-1]] for i in range(ns)])), float(pr.q.sum() / ns)

    def perdida(L, nombre):
        T = union.teselar(union.Pieza(geo.cilindro([0, 0, 0], [1, 0, 0], d / 2, L), "tubo"), 0.01, 0.15)[0]
        conds = [{"name": k, "kind": k, "dir": "caudal" if k == "entrada" else "", "value": q * 60000 if k == "entrada" else 0.0,
                  "tris": _evs1(os.path.join(carpeta, f"{nombre}_{k}.evs"), T[np.abs(T[:, :, 0] - x).max(1) < 1e-6])} for x, k in ((0.0, "entrada"), (L, "salida"))]
        np.save(os.path.join(carpeta, f"{nombre}_occ.npy"), np.ones((1, 1, 1), bool))
        r = foam.study(dict(fluid_rho=pr.rho, fluid_mu=pr.mu, h=h, work=os.path.join(carpeta, nombre), stl=_stl(os.path.join(carpeta, f"{nombre}.stl"), T),
                            fluid=os.path.join(carpeta, f"{nombre}_occ.npy"), origin=(np.array([L * 0.37, 0.013, 0.017]) - h / 2).tolist(), min_mm=[0.0, -d / 2, -d / 2],
                            max_mm=[L, d / 2, d / 2], conditions=conds, turbulence="kOmegaSST", roughness_ks_mm=pr.ks, iterations=250, background_level=2,
                            vtu=os.path.join(carpeta, f"{nombre}.vtu"), field=os.path.join(carpeta, f"{nombre}.evf")))
        return r["pressure_drop_pa"]
    a, b = 8 * d, 26 * d
    return float((perdida(b, "tubo_b") - perdida(a, "tubo_a")) / fis.perdida_rozamiento(q, d, b - a, pr.rho, pr.mu, pr.ks) - 1)


def caudales(dis, enc, carpeta, nombre="cfd"):
    """CFD contrastado. Una sola malla puede engañar: la misma pieza ha dado de un 5 a un 14 % de desvío solo por cambiar el tamaño
    de celda. Cuando el reparto ya está cerca de lo pedido se repite con otra malla y, si no coinciden, con una tercera; vale la
    mediana, y lo que se separan es la incertidumbre que va al informe."""
    a = cfd(dis, enc, carpeta, nombre=nombre)
    if a is None or len(a["reparto"]) < 2:
        return a
    obj, tol = dis["pr"].q / dis["pr"].q.sum(), enc["reparto_tol_pct"]
    r = [a]

    def separan(x, y):
        return float(np.abs((np.array(x["reparto"]) - y["reparto"]) / obj).max() * 100)
    if np.abs(np.array(a["reparto"]) / obj - 1).max() * 100 < 3 * tol:
        r.append(cfd(dis, enc, carpeta, h=a["h_mm"] * 1.1, nombre=f"{nombre}b"))
        if separan(*r) > 0.6 * tol:
            r.append(cfd(dis, enc, carpeta, h=a["h_mm"] * 1.05, nombre=f"{nombre}c"))
    x = np.median([y["reparto"] for y in r], axis=0)
    x /= x.sum()
    a["incertidumbre_reparto_pct"] = float(np.mean([np.abs((np.array(y["reparto"]) - x) / obj) for y in r], axis=0).max() * 100) if len(r) > 1 else None
    a["mallas"] = [{"h_mm": y["h_mm"], "celdas": y["celdas"], "reparto": y["reparto"], "perdida_pa": y["perdida_pa"]} for y in r]
    a.update(reparto=x.tolist(), salidas_l_min=(x * sum(a["salidas_l_min"])).tolist(), perdida_pa=float(np.median([y["perdida_pa"] for y in r])),
             converge=all(y["converge"] for y in r))
    return a


# ---------------------------------------------------------------- impresión

TOLERANCIA_ANGULO = 4.0      # las ramas de un nudo se estrechan unos 3°: un tramo a 45° queda ahí a 42°


def impresion(dis, enc):
    """Superficies que cuelgan a menos del ángulo mínimo en la pieza tal como se imprime, y espesor real de las paredes."""
    g, perfil = dis["pieza"], dis["perfil"]
    T, N, I, nom = union.teselar(g["impreso"], 0.04, 0.15)
    n = np.cross(T[:, 1] - T[:, 0], T[:, 2] - T[:, 0])
    A = np.linalg.norm(n, axis=1) / 2
    n /= np.maximum(2 * A, 1e-30)[:, None]
    z = T[:, :, 2].mean(1)
    cuelga = (n[:, 2] < -math.cos(math.radians(perfil["angulo_min"] - TOLERANCIA_ANGULO))) & (z > 0.05)
    etiqueta = np.array([str(x) for x in nom], dtype=object)[I]
    canal = np.array([e.startswith("Canal") for e in etiqueta], bool)
    # techo de un canal redondo de diámetro admisible: la guía lo da por bueno sin soporte
    permitido = np.zeros(len(T), bool)
    d_max = perfil["d_circular_max"]
    for k in range(len(dis["sol"]["d"])):
        if dis["sol"]["d"][k] <= d_max + 1e-6:
            permitido |= canal & (etiqueta == f"Canal tramo {k}")
    # dentro de un nudo vale lo mismo para la parte que ya es una rama redonda de diámetro admisible
    red, N, d = dis["sol"]["red"], dis["sol"]["N"], dis["sol"]["d"]
    C = T.mean(1)
    for j in range(red.nudos):
        m = np.flatnonzero(canal & (etiqueta == f"Canal nudo {j}"))
        if len(m) == 0:
            continue
        ks = [red.padres[j]] + red.hijos[j]
        ejes = [_u(g["E"][k][0][-2] - g["E"][k][0][-1]) if k == red.padres[j] else _u(g["E"][k][0][1] - g["E"][k][0][0]) for k in ks]
        s_ = np.stack([(C[m] - N[j]) @ e for e in ejes], 1)
        r_ = np.stack([np.linalg.norm(C[m] - N[j] - np.maximum(s_[:, q], 0)[:, None] * e, axis=1) - d[k] / 2 for q, (k, e) in enumerate(zip(ks, ejes))], 1)
        q = r_.argmin(1)
        fino = np.array([d[k] <= d_max + 1e-6 for k in ks])[q]
        permitido[m] = fino & ((s_[np.arange(len(m)), q] > 1.1 * max(d[k] for k in ks) / 2) | (max(d[k] for k in ks) <= d_max + 1e-6))
    for b in dis["bocas"]:
        if g["pilotos"][b["nombre"]] <= d_max + 1e-6:
            permitido |= canal & (etiqueta == f"Canal {b['nombre']}")
    malo = cuelga & ~permitido
    por = {}
    for e in set(etiqueta[malo].tolist()):
        a = float(A[malo & (etiqueta == e)].sum())
        if a > 0.5:
            por[e or "sin nombre"] = a
    lo, hi = T.reshape(-1, 3).min(0), T.reshape(-1, 3).max(0)
    vol = union.volumen(g["impreso"].forma) / 1000
    base = float(A[(np.abs(T[:, :, 2]).max(1) < 1e-3)].sum())
    pl = perfil["placa"]
    margen = fab.cabe_en_maquina(*(hi - lo), *pl, perfil["holgura_borde"])
    t = espesor(dis)
    return {"voladizo_mm2": float(A[malo].sum()), "voladizo_por_zona": dict(sorted(por.items(), key=lambda x: -x[1])), "techos_permitidos_mm2": float(A[cuelga & permitido].sum()),
            "area_total_mm2": float(A.sum()), "contacto_placa_mm2": base, "volumen_cm3": vol, "masa_impresa_g": vol * perfil["mat"]["rho"],
            "tamano_mm": (hi - lo).tolist(), "margen_maquina_mm": margen, "horas": vol / perfil["velocidad_cm3_h"] if perfil["velocidad_cm3_h"] else None,
            "pared_min_real_mm": t["min"], "pared_p1_mm": t["p1"], "pared_min_pedida_mm": perfil["pared_min"], "punto_pared_min": t["punto"],
            "cumple": float(A[malo].sum()) < 0.005 * float(A.sum()) and margen >= 0 and g["ficha"]["se_sale_mm"] <= fab.TOLERANCIA_ESPACIO
            and not any(n["aviso"] for n in g["nudos"]) and t["p1"] >= 0.9 * perfil["pared_min"] and t["min"] >= 0.7 * perfil["pared_min"]}


def mecanizado(dis, enc):
    """Bloque taladrado: brocas al alcance, paredes que quedan, amarres necesarios y material que se quita."""
    from .trazado import dist_segmentos
    g, perfil = dis["pieza"], dis["perfil"]
    lo, hi = np.array(g["bloque"]["min"]), np.array(g["bloque"]["max"])
    margen = fab.cabe_en_maquina(*(hi - lo), *perfil["placa"], 0.0)
    t = espesor(dis)
    largos = [x for x in g["taladros"] if x["largo_mm"] / x["d_mm"] > perfil["esbeltez_max"]]
    juntos = []                                              # taladros que no se cruzan pero dejan un tabique demasiado fino
    q = [(np.array(x["desde"]), np.array(x["desde"]) + np.array(x["direccion"]) * x["largo_mm"], x["d_mm"] / 2, x["nombre"]) for x in g["taladros"]]
    for i in range(len(q)):
        for j in range(i):
            s = dist_segmentos(q[i][0], q[i][1], q[j][0], q[j][1]) - q[i][2] - q[j][2]
            if 0 < s < perfil["pared_min"]:
                juntos.append(f"{q[j][3]} y {q[i][3]}: {s:.2f} mm")
    ejes = {tuple(np.round(x["direccion"], 3)) for x in g["taladros"]} | ({(0.0, 0.0, -1.0)} if dis["anclajes"] else set())
    bruto, neto = float(np.prod(hi - lo)) / 1000, union.volumen(g["final"].forma) / 1000
    return {"tipo": "mecanizado", "voladizo_mm2": 0.0, "tamano_mm": (hi - lo).tolist(), "margen_maquina_mm": margen, "amarres": len(ejes), "tapones": len(g["tapones"]),
            "volumen_cm3": neto, "viruta_cm3": bruto - neto, "taladros_largos": [f"{x['nombre']}: L/d {x['largo_mm'] / x['d_mm']:.1f}" for x in largos], "tabiques_finos": juntos,
            "pared_min_real_mm": t["min"], "pared_p1_mm": t["p1"], "pared_min_pedida_mm": perfil["pared_min"], "punto_pared_min": t["punto"],
            "cumple": margen >= 0 and not largos and not juntos and t["min"] >= 0.95 * perfil["pared_min"]}


def fabricacion(dis, enc):
    """La comprobación que toca según el proceso del encargo."""
    return mecanizado(dis, enc) if "bloque" in dis["pieza"] else {"tipo": "impresion", **impresion(dis, enc)}


def espesor(dis, n=6000):
    """Espesor de pared medido: desde puntos de los canales, distancia hasta la superficie exterior más cercana."""
    from scipy.spatial import cKDTree
    T, N, I, nom = union.teselar(dis["pieza"]["final"], 0.03, 0.15)
    e = np.array([str(x) for x in nom], dtype=object)[I]
    dentro = np.array([x.startswith("Canal") for x in e], bool)
    fuera = np.array([x.startswith(("Exterior", "Nudo", "Base")) for x in e], bool)
    A = np.linalg.norm(np.cross(T[:, 1] - T[:, 0], T[:, 2] - T[:, 0]), axis=1) / 2
    rng = np.random.default_rng(0)

    def muestra(sel, m):
        i = rng.choice(np.flatnonzero(sel), m, p=A[sel] / A[sel].sum())
        r = np.sort(rng.random((m, 2)), axis=1)
        w = np.stack([r[:, 0], r[:, 1] - r[:, 0], 1 - r[:, 1]], 1)
        return (T[i] * w[:, :, None]).sum(1)
    from ..fea import _closest_on_triangles
    P = muestra(dentro, n)
    F = T[fuera]
    c = F.mean(1)
    arbol = cKDTree(c)
    _, j = arbol.query(P, k=24)
    d = np.full(len(P), 1e9)
    for q in range(j.shape[1]):
        t = F[j[:, q]]
        d = np.minimum(d, np.linalg.norm(_closest_on_triangles(P, t[:, 0], t[:, 1], t[:, 2]) - P, axis=1))
    i = int(d.argmin())
    return {"min": float(d.min()), "p1": float(np.percentile(d, 1)), "mediana": float(np.median(d)), "punto": P[i].tolist()}
