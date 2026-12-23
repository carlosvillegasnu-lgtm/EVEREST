"""El encargo: lo que se pide, en datos. Se llega a él desde un texto (aquí, sin IA) o desde un croquis que Claude
traduce a este mismo formato. Todo lo que no se ha dicho se supone y queda en «supuestos», para que se pueda corregir.

Ejes: x = largo (izquierda → derecha), y = fondo (delante → detrás), z = alto. Milímetros.
"""
import copy
import math
import re
import unicodedata

import numpy as np

from . import fabricacion as fab

def _agua(T, p):
    r = 1000 * (1 - (T + 288.9414) / (508929.2 * (T + 68.12963)) * (T - 3.9863) ** 2)
    return r, 2.414e-5 * 10 ** (247.8 / (T + 133.15))


def _vg46(T, p):
    """Walther (ASTM D341) por 46 cSt a 40 °C y 6,8 cSt a 100 °C, valores típicos de un ISO VG 46."""
    y = [math.log10(math.log10(v + 0.7)) for v in (46.0, 6.8)]
    x = [math.log10(t + 273.15) for t in (40.0, 100.0)]
    b = (y[0] - y[1]) / (x[1] - x[0])
    nu = 10 ** (10 ** (y[0] - b * (math.log10(T + 273.15) - x[0]))) - 0.7
    r = 860.0 * (1 - 7.5e-4 * (T - 40))
    return r, nu * 1e-6 * r


def _aire(T, p):
    """Gas ideal a la presión de trabajo; viscosidad de Sutherland."""
    K = T + 273.15
    return (p + 1.013) * 1e5 / (287.05 * K), 1.716e-5 * (K / 273.15) ** 1.5 * (273.15 + 110.4) / (K + 110.4)


# T: temperatura a la que se toman los datos si el encargo no la dice. leyes: propiedades a otra temperatura (y presión, en el aire).
FLUIDOS = {
    "agua": dict(nombre="Agua", T=20.0, leyes=_agua, rango=(0, 100)),
    "aceite": dict(nombre="Aceite hidráulico ISO VG 46", T=40.0, leyes=_vg46, rango=(0, 110)),
    "glicol": dict(nombre="Agua con 50 % de glicol", T=20.0, rho=1070.0, mu=4.9e-3),
    "queroseno": dict(nombre="Queroseno", T=20.0, rho=800.0, mu=1.6e-3),
    "aire": dict(nombre="Aire", T=20.0, leyes=_aire, rango=(-50, 400)),
}


def propiedades(nombre, T, p_bar):
    """Densidad y viscosidad del fluido a la temperatura del encargo, y un aviso si no se conocen a esa temperatura."""
    f = FLUIDOS[nombre]
    T = f["T"] if T is None else T
    if "leyes" in f:
        lo, hi = f["rango"]
        if not lo <= T <= hi:
            raise ValueError(f"{f['nombre']}: EVEREST solo conoce sus propiedades entre {lo} y {hi} °C. Da su densidad y viscosidad")
        r, m = f["leyes"](T, p_bar)
        return {"nombre": f"{f['nombre']} a {T:g} °C", "rho": float(r), "mu": float(m)}, T, None
    aviso = None if abs(T - f["T"]) < 5 else f"Densidad y viscosidad de «{f['nombre']}» a {f['T']:g} °C, no a {T:g} °C"
    return {"nombre": f"{f['nombre']} a {f['T']:g} °C", "rho": f["rho"], "mu": f["mu"]}, T, aviso


CARAS = {"izquierda": (0, -1), "derecha": (0, 1), "delante": (1, -1), "detras": (1, 1), "abajo": (2, -1), "arriba": (2, 1)}
NOMBRE_CARA = {v: k for k, v in CARAS.items()}

BASE = {
    "nombre": "Manifold", "familia": "manifold", "proceso": "lpbf", "material": None, "maquina": {},
    "fluido": None, "caudal_l_min": None, "presion_bar": None, "temperatura_c": None, "caudal_masa_kg_s": None,
    "espacio": None, "entrada": None, "salidas": None, "anclajes": None, "obstaculos": [],
    "seguridad": 2.0, "reparto_tol_pct": 5.0, "perdida_max_bar": None, "velocidad_max": None,
    "relacion_areas_max": 1.0, "pesos": {"perdida": 1.0, "masa": 1.0}, "orientacion": None, "nudos": "everest", "supuestos": [],
}


def _llano(t):
    t = unicodedata.normalize("NFD", t.lower())
    return "".join(c for c in t if unicodedata.category(c) != "Mn")


NUM = r"(\d+(?:[.,]\d+)?)"
CARDINALES = {"un": 1, "una": 1, "uno": 1, "dos": 2, "tres": 3, "cuatro": 4, "cinco": 5, "seis": 6, "siete": 7, "ocho": 8}
CARD = r"(\d+|" + "|".join(CARDINALES) + r")"


def _f(s):
    return float(s.replace(",", "."))


def _n(s):
    return CARDINALES[s] if s in CARDINALES else int(s)


CARA_RE = [("izquierda", r"izquierd[ao]"), ("derecha", r"derech[ao]"), ("delante", r"delante|frente|frontal(?:es)?"),
           ("detras", r"detras|atras|traser[ao]s?|posterior(?:es)?"), ("arriba", r"arriba|encima|superior(?:es)?"),
           ("abajo", r"abajo|debajo|inferior(?:es)?|base")]


def _caras(t):
    """Caras nombradas en un trozo de texto, en orden de aparición."""
    out = []
    for c, r in CARA_RE:
        for m in re.finditer(r"\b(?:" + r + r")\b", t):
            out.append((m.start(), c))
    return [c for _, c in sorted(out)]


def desde_texto(texto):
    """Encargo a partir de un texto en español. Solo entiende lo que se puede leer sin adivinar; lo demás queda sin poner
    (y luego se supone a la vista). Devuelve el encargo y lo que ha entendido, frase a frase."""
    t = _llano(texto).replace("×", "x").replace("ø", "d=")
    e, leido = {}, []

    def ve(campo, valor, que):
        e[campo] = valor
        leido.append(que)

    # proceso y material
    if re.search(r"\b(mecaniz\w+|fresad\w+|cnc|taladrad\w+ en bloque)\b", t) and not re.search(r"impres|imprim|lpbf|slm|aditiv|\b3d\b", t):
        ve("proceso", "cnc", "proceso: mecanizado")
    elif re.search(r"impres|imprim|lpbf|slm|aditiv|\b3d\b|lecho de polvo", t):
        ve("proceso", "lpbf", "proceso: impresión LPBF")
    for clave, r in (("alsi10mg", r"alsi10mg"), ("al6082", r"6082"), ("in718", r"inconel\s*718|in718"), ("in625", r"inconel\s*625|in625"),
                     ("ti64", r"ti-?6al-?4v|ti64|titanio"), ("ph174", r"17-?4"), ("ss316l", r"316l?|inox\w*"),
                     ("in718", r"inconel"), ("alumi", r"alumini?o?\b")):
        if re.search(r"\b(?:" + r + r")", t):
            if clave == "alumi":
                clave = "al6082" if e.get("proceso") == "cnc" else "alsi10mg"
            ve("material", clave, "material: " + fab.MATERIALES[clave]["nombre"])
            break
    # fluido y condiciones
    for clave, r in (("glicol", r"glicol"), ("aceite", r"aceite|hidraulic"), ("queroseno", r"queroseno|rp-?1"), ("agua", r"\bagua\b"), ("aire", r"\baire\b")):
        if re.search(r, t):
            ve("fluido", clave, "fluido: " + FLUIDOS[clave]["nombre"])
            break
    m = re.search(NUM + r"\s*(l/min|lpm|litros?\s*(?:por|/)\s*min\w*|l/h|m3/h|m³/h|l/s|kg/s|kg/min|g/s)", t)
    if m:
        v, u = _f(m[1]), m[2]
        if u in ("kg/s", "kg/min", "g/s"):
            v = v / 60 if u == "kg/min" else v / 1000 if u == "g/s" else v
            ve("caudal_masa_kg_s", v, f"caudal: {v:g} kg/s")
        else:
            k = 1 / 60 if u == "l/h" else 1000 / 60 if u in ("m3/h", "m³/h") else 60 if u == "l/s" else 1
            ve("caudal_l_min", v * k, f"caudal: {v * k:g} L/min")
    m = re.search(r"perdida(?:\s+de\s+carga)?[^.;]{0,40}?" + NUM + r"\s*(mbar|bar|kpa|mpa)", t)
    if m:
        v = _f(m[1]) * {"bar": 1, "mbar": 1e-3, "kpa": 0.01, "mpa": 10}[m[2]]
        ve("perdida_max_bar", v, f"pérdida de carga máxima: {v:g} bar")
        t = t[:m.start()] + " " * (m.end() - m.start()) + t[m.end():]
    m = re.search(NUM + r"\s*(bar(?:es)?|mpa|kpa|psi)\b", t)
    if m:
        v = _f(m[1]) * {"b": 1, "m": 10, "k": 0.01, "p": 0.0689476}[m[2][0]]
        ve("presion_bar", v, f"presión: {v:g} bar")
    m = re.search(NUM + r"\s*(?:°|º|grados?\s*)\s*c?(?:entigrados|elsius)?\b(?!\s*de\s+incl)", t)
    if m:
        ve("temperatura_c", _f(m[1]), f"temperatura: {_f(m[1]):g} °C")
    m = re.search(r"(?:coeficiente|factor)\s+de\s+seguridad\s*(?:de|=|:)?\s*" + NUM, t)
    if m:
        ve("seguridad", _f(m[1]), f"coeficiente de seguridad: {_f(m[1]):g}")
    m = re.search(r"reparto[^.;]{0,30}?" + NUM + r"\s*%", t)
    if m:
        ve("reparto_tol_pct", _f(m[1]), f"reparto entre salidas: ±{_f(m[1]):g} %")
    # máquina
    m = re.search(r"(?:maquina|impresora|placa|volumen de impresion)[^.;\d]{0,30}" + NUM + r"\s*x\s*" + NUM + r"\s*x\s*" + NUM, t)
    if m:
        ve("maquina", {"placa": [_f(m[i]) for i in (1, 2, 3)]}, f"máquina: {m[1]} × {m[2]} × {m[3]} mm")
        t = t[:m.start()] + " " * (m.end() - m.start()) + t[m.end():]
    # espacio
    m = re.search(NUM + r"\s*(?:mm|cm)?\s*x\s*" + NUM + r"\s*(?:mm|cm)?\s*x\s*" + NUM + r"\s*(mm|cm)?", t)
    if m:
        k = 10 if (m[4] == "cm") else 1
        s = [_f(m[i]) * k for i in (1, 2, 3)]
        ve("espacio", {"min": [0, 0, 0], "max": s}, f"espacio: {s[0]:g} × {s[1]:g} × {s[2]:g} mm (largo × fondo × alto)")
    # bocas
    rosca = r"g\s*(1/8|1/4|3/8|1/2|3/4|1)\b(?!/)"
    trozos = re.split(r"[.;\n]|,(?!\d)|\by\b(?=\s+(?:una|dos|tres|cuatro|cinco|seis|siete|ocho|\d+|la|el|las|los)\s+(?:entrada|salida|anclaj|tornill|agujer|pie))", t)
    entrada, salidas, resto = {}, {}, None
    for tr in trozos:
        quien = "entrada" if re.search(r"\bentradas?\b", tr) else "salida" if re.search(r"\bsalidas?\b", tr) else None
        ancl = re.search(r"\b(anclaj\w*|tornill\w*|fijaci\w*|patas?|pies?)\b", tr)
        if ancl and not quien:
            resto = "anclaje"
            m = re.search(CARD + r"\s+(?:anclaj\w*|tornill\w*|puntos? de (?:anclaje|fijacion)|patas?|pies?)", tr)
            mt = re.search(r"\bm(4|5|6|8|10|12)\b", tr)
            a = e.setdefault("_anclajes", {})
            if m:
                a["n"] = _n(m[1])
            if mt:
                a["tornillo"] = "M" + mt[1]
            leido.append("anclajes: " + (f"{a['n']} " if "n" in a else "") + a.get("tornillo", ""))
            continue
        if quien is None and resto in ("entrada", "salida") and re.search(rosca + r"|separad|cada\s+\d|\b(?:arriba|abajo|izquierda|derecha|delante|detras)\b", tr):
            quien = resto
        if quien is None:
            continue
        resto = quien
        d = entrada if quien == "entrada" else salidas
        m = re.search(CARD + r"\s+" + quien + r"s?\b", tr)
        if m:
            d["n"] = _n(m[1])
        c = _caras(tr)
        if c:
            d["caras"] = c
        m = re.search(rosca, tr)
        if m:
            d["rosca"] = "G" + m[1]
        m = re.search(r"(?:separad\w*|cada|a)\s+(?:entre\s+ellas\s+)?" + NUM + r"\s*mm", tr)
        if m and quien == "salida":
            d["paso"] = _f(m[1])
        m = re.search(r"(?:diametro|d=)\s*(?:interior\s*)?(?:de\s*)?" + NUM, tr)
        if m:
            d["d"] = _f(m[1])
        m = re.search(r"a\s+" + NUM + r"\s*mm\s+de\s+(?:altura|alto)", tr)
        if m:
            d["altura"] = _f(m[1])
    if entrada:
        if entrada.get("n", 1) != 1:
            raise ValueError("De momento la familia «manifold» tiene una sola entrada")
        e["_entrada"] = entrada
        leido.append("entrada: " + ", ".join(entrada.get("caras", [])[:1] + ([entrada["rosca"]] if "rosca" in entrada else [])))
    if salidas:
        e["_salidas"] = salidas
        leido.append(f"salidas: {salidas.get('n', '?')} " + ", ".join(salidas.get("caras", []) + ([salidas["rosca"]] if "rosca" in salidas else [])
                                                                      + ([f"cada {salidas['paso']:g} mm"] if "paso" in salidas else [])))
    # obstáculos: «obstáculo de 20 mm de diámetro en x=100 y=50», «caja prohibida de 30x20x40 en 10,20,0»
    for m in re.finditer(r"(?:obstaculo|tornillo de paso|hueco|columna)[^.;]*?(?:diametro\s*(?:de\s*)?" + NUM + r"|" + NUM + r"\s*mm\s+de\s+diametro)[^.;]*?x\s*=\s*" + NUM + r"[^.;]*?y\s*=\s*" + NUM, t):
        d = _f(m[1] or m[2])
        e.setdefault("obstaculos", []).append({"tipo": "cilindro", "x": _f(m[3]), "y": _f(m[4]), "d": d})
        leido.append(f"obstáculo: cilindro vertical de {d:g} mm en x={m[3]}, y={m[4]}")
    m = re.search(r"(mas ligero|minima masa|poco peso|ligera?\b)", t)
    if m:
        ve("pesos", {"perdida": 0.5, "masa": 2.0}, "prioridad: ligereza")
    m = re.search(r"(minima perdida|menos perdida|prioridad[^.;]*perdida)", t)
    if m:
        ve("pesos", {"perdida": 2.0, "masa": 0.5}, "prioridad: poca pérdida de carga")
    if re.search(r"\b(rhino|grasshopper)\b", t):
        ve("nudos", "rhino", "uniones con Rhino/Grasshopper")
    return e, leido


# ---------------------------------------------------------------- completar y revisar

def _rosca_para(d):
    for n, (_, taladro, _) in fab.ROSCAS_G.items():
        if taladro >= d + 1.0:
            return n
    return "G1"


def _boca(b, nombre, perfil):
    if b.get("rosca"):
        r = b["rosca"].upper().replace(" ", "")
        if r not in fab.ROSCAS_G:
            raise ValueError(f"{nombre}: rosca «{b['rosca']}» no disponible (hay {', '.join(fab.ROSCAS_G)})")
        mayor, taladro, prof = fab.ROSCAS_G[r]
        pared = max(perfil["pared_min"], 0.2 * mayor, 2.5)
        return dict(rosca=r, d_mayor=mayor, d_taladro=taladro, prof=prof, d_boca=2 * math.ceil(mayor / 2 + pared), d_canal_max=taladro - 1.0)
    raise ValueError(f"{nombre}: falta la rosca")


def completar(datos):
    """Rellena lo que falta (cada suposición queda escrita), coloca las bocas y comprueba que el encargo tiene sentido."""
    d = copy.deepcopy(BASE)
    for k, v in datos.items():
        if k.startswith("_"):
            continue
        if k not in d:
            raise ValueError(f"El encargo no tiene el campo «{k}»")
        if v is not None:
            d[k] = v
    sup = list(d["supuestos"])

    def supone(campo, valor, texto):
        d[campo] = valor
        if texto not in sup:
            sup.append(texto)

    if d["familia"] != "manifold":
        raise ValueError("De momento la única familia de piezas disponible es «manifold»")
    if d["material"] is None:
        supone("material", "al6082" if d["proceso"] == "cnc" else "alsi10mg", "Material no indicado: " + ("aluminio 6082-T6" if d["proceso"] == "cnc" else "AlSi10Mg"))
    perfil = fab.perfil(d["proceso"], d["material"], d["maquina"])
    if d["presion_bar"] is None:
        supone("presion_bar", 10.0, "Presión no indicada: 10 bar")
    if d["fluido"] is None:
        supone("fluido", "agua", "Fluido no indicado: agua")
    if isinstance(d["fluido"], str) and d["fluido"] in FLUIDOS:
        sin_t = d["temperatura_c"] is None
        d["fluido"], T, av = propiedades(d["fluido"], d["temperatura_c"], d["presion_bar"])
        if sin_t:
            supone("temperatura_c", T, f"Temperatura no indicada: {T:g} °C")
        if av:
            sup.append(av)
    fl = d["fluido"]
    if not isinstance(fl, dict) or not {"rho", "mu"} <= set(fl):
        raise ValueError(f"Fluido desconocido «{d['fluido']}»: usa {', '.join(FLUIDOS)} o da su densidad y viscosidad")
    d["fluido"] = {"nombre": fl.get("nombre", "Fluido"), "rho": float(fl["rho"]), "mu": float(fl["mu"])}
    if d["caudal_l_min"] is None and d["caudal_masa_kg_s"] is not None:
        d["caudal_l_min"] = d["caudal_masa_kg_s"] / d["fluido"]["rho"] * 60000
    if d["caudal_l_min"] is None:
        supone("caudal_l_min", 20.0, "Caudal no indicado: 20 L/min")
    if d["temperatura_c"] is None:
        supone("temperatura_c", 20.0, "Temperatura no indicada: 20 °C")
    if isinstance(d["espacio"], (list, tuple)):
        d["espacio"] = {"min": [0, 0, 0], "max": list(d["espacio"])}
    if d["espacio"] is None:
        supone("espacio", {"min": [0, 0, 0], "max": [200, 100, 80]}, "Espacio no indicado: 200 × 100 × 80 mm")
    lo, hi = np.array(d["espacio"]["min"], float), np.array(d["espacio"]["max"], float)
    if (hi - lo < 15).any():
        raise ValueError("El espacio disponible es demasiado pequeño: al menos 15 mm en cada dirección")
    d["espacio"] = {"min": lo.tolist(), "max": hi.tolist()}
    if d["velocidad_max"] is None:
        if d["fluido"]["rho"] < 300:
            v, por = 60.0, "práctica habitual en gases, sin contrastar"
        elif "aceite" in _llano(d["fluido"]["nombre"]):
            v, por = (4.5, "guía de líneas de presión hasta 35 bar, 15 pies/s") if d["presion_bar"] <= 35 else (6.0, "guía de líneas de presión de más de 35 bar, 20 pies/s")
        else:
            v, por = 5.0, "práctica habitual, sin contrastar"
        supone("velocidad_max", v, f"Velocidad máxima en los canales: {v:g} m/s ({por})")

    if d["caudal_l_min"] <= 0 or d["presion_bar"] < 0 or d["seguridad"] < 1:
        raise ValueError("El caudal tiene que ser positivo, la presión no negativa y el coeficiente de seguridad al menos 1")

    # bocas: de la forma corta (cara, número, paso) a posiciones
    from .fisica import diametro_por_velocidad
    q = d["caudal_l_min"] / 60000
    ent, sal, anc = _formas_cortas(d, datos, lo, hi)
    if d["salidas"] is None:
        n = sal.get("n")
        if n is None:
            n = 4
            sup.append("Número de salidas no indicado: 4")
        if n > 8:
            raise ValueError("De momento se admiten hasta 8 salidas")
        caras = sal.get("caras") or []
        if not caras:
            caras = ["arriba"]
            sup.append("Cara de las salidas no indicada: arriba")
        dd = diametro_por_velocidad(q / n, 0.6 * d["velocidad_max"])
        r = sal.get("rosca") or _rosca_para(max(dd, perfil["canal_min"], sal.get("d", 0)))
        if not sal.get("rosca"):
            sup.append(f"Rosca de las salidas no indicada: {r}")
        d["salidas"] = _colocar(caras, n, sal.get("paso"), sal.get("altura"), lo, hi, r, perfil, sup, media="abajo" in (ent.get("caras") or []))
    if d["entrada"] is None:
        caras = ent.get("caras") or []
        usadas = {tuple(np.sign(s["dir"]).astype(int)) for s in d["salidas"]}
        if not caras:
            caras = [c for c in ("izquierda", "delante", "abajo", "derecha", "detras", "arriba")
                     if tuple(int(CARAS[c][1]) if i == CARAS[c][0] else 0 for i in range(3)) not in usadas][:1]
            sup.append(f"Cara de la entrada no indicada: {caras[0]}")
        dd = diametro_por_velocidad(q, 0.6 * d["velocidad_max"])
        r = ent.get("rosca") or _rosca_para(max(dd, perfil["canal_min"], ent.get("d", 0)))
        if not ent.get("rosca"):
            sup.append(f"Rosca de la entrada no indicada: {r}")
        d["entrada"] = _colocar(caras[:1], 1, None, ent.get("altura"), lo, hi, r, perfil, sup,
                                media=any(s["dir"][2] < -0.5 for s in d["salidas"]))[0]
        d["entrada"]["nombre"] = "Entrada"
    for i, b in enumerate([d["entrada"]] + d["salidas"]):
        b.setdefault("nombre", "Entrada" if i == 0 else f"Salida {i}")
        b["pos"], b["dir"] = [float(x) for x in b["pos"]], [float(x) for x in b["dir"]]
        n = np.array(b["dir"])
        if abs(np.linalg.norm(n) - 1) > 1e-6 or np.count_nonzero(np.abs(n) > 1e-6) != 1:
            raise ValueError(f"{b['nombre']}: la dirección tiene que ser perpendicular a una cara del espacio")
        if not b.get("rosca"):
            b["rosca"] = _rosca_para(max(diametro_por_velocidad(q / (1 if i == 0 else len(d["salidas"])), 0.6 * d["velocidad_max"]), perfil["canal_min"]))
            sup.append(f"{b['nombre']}: rosca no indicada, {b['rosca']}")
        b.update(_boca(b, b["nombre"], perfil))
        p = np.array(b["pos"])
        if (p < lo - 1e-6).any() or (p > hi + 1e-6).any():
            raise ValueError(f"{b['nombre']} está fuera del espacio disponible")
        R = b["d_boca"] / 2
        lat = [k for k in range(3) if abs(n[k]) < 0.5]
        if any(p[k] - R < lo[k] - 1e-6 or p[k] + R > hi[k] + 1e-6 for k in lat):
            raise ValueError(f"{b['nombre']} ({b['rosca']}) no cabe: su boca de {b['d_boca']:g} mm se sale del espacio")
    bocas = [d["entrada"]] + d["salidas"]
    for i, a in enumerate(bocas):
        for b in bocas[i + 1:]:
            if np.allclose(a["dir"], b["dir"]) and np.linalg.norm(np.subtract(a["pos"], b["pos"])) < (a["d_boca"] + b["d_boca"]) / 2 + 1:
                raise ValueError(f"{a['nombre']} y {b['nombre']} se pisan: sepáralas o usa una rosca menor")
    d["obstaculos"] = [_obstaculo(o, i) for i, o in enumerate(d["obstaculos"] or [])]
    if d["anclajes"] is None:
        n = anc.get("n")
        t = anc.get("tornillo")
        if n is None:
            n = 2 if hi[0] - lo[0] < 120 else 4
            sup.append(f"Anclajes no indicados: {n} en la base")
        if t is None:
            t = "M5"
            sup.append("Tornillo de anclaje no indicado: M5")
        d["anclajes"] = _anclajes(n, t, lo, hi, bocas, d["obstaculos"], sup)
    for i, a in enumerate(d["anclajes"]):
        a.setdefault("nombre", f"Anclaje {i + 1}")
        a.setdefault("tornillo", "M5")
        if a["tornillo"] not in fab.TORNILLOS:
            raise ValueError(f"{a['nombre']}: tornillo «{a['tornillo']}» no disponible ({', '.join(fab.TORNILLOS)})")
        a["d_paso"], a["d_cabeza"] = fab.TORNILLOS[a["tornillo"]]
        a["pos"] = [float(a["pos"][0]), float(a["pos"][1]), float(lo[2])]
    d["supuestos"] = sup
    return d


def _obstaculo(o, i):
    """Columna vertical (x, y, d) o caja (min, max). Lo que no se entiende se rechaza: una zona prohibida ignorada es una pieza inservible."""
    nom = o.get("nombre", f"Obstáculo {i + 1}")
    try:
        if o.get("tipo", "caja") == "caja" and "min" in o:
            a, b = np.array(o["min"], float), np.array(o["max"], float)
            if a.shape != (3,) or b.shape != (3,) or np.any(b <= a):
                raise ValueError
            return {"tipo": "caja", "min": a.tolist(), "max": b.tolist(), "nombre": nom}
        r = {"tipo": "cilindro", "x": float(o["x"]), "y": float(o["y"]), "d": float(o["d"]), "nombre": nom}
        if o.get("tipo", "cilindro") != "cilindro" or r["d"] <= 0:
            raise ValueError
        return r
    except (KeyError, TypeError, ValueError):
        raise ValueError(f"{nom}: tiene que ser una columna vertical (x, y, d) o una caja (min, max)") from None


def _formas_cortas(d, datos, lo, hi):
    """Bocas y anclajes como los da una persona o quien lee su croquis: «4 en la cara de arriba cada 45 mm», o la cara y un punto.
    Devuelve lo que falta por colocar; lo que ya trae posición se queda en d."""
    def cara(c):
        c = _llano(str(c))
        if c not in CARAS:
            raise ValueError(f"Cara desconocida «{c}»: usa {', '.join(CARAS)}")
        return c

    def corta(x):
        r = {k: v for k, v in x.items() if k not in ("cara", "caras") and v is not None}
        cs = x.get("caras") or ([x["cara"]] if x.get("cara") else [])
        return {**r, "caras": [cara(c) for c in cs]}

    def boca(b):
        b = dict(b)
        if "dir" not in b:
            if not b.get("cara"):
                raise ValueError("Una boca con posición necesita también su cara")
            eje, s = CARAS[cara(b.pop("cara"))]
            b["dir"] = [float(s) if i == eje else 0.0 for i in range(3)]
            b["pos"] = [float(v) for v in b["pos"]]
            b["pos"][eje] = float(hi[eje] if s > 0 else lo[eje])
        b.pop("cara", None)
        return b
    ent, sal, anc = datos.get("_entrada") or {}, datos.get("_salidas") or {}, datos.get("_anclajes") or {}
    if isinstance(d["entrada"], dict):
        if "pos" in d["entrada"]:
            d["entrada"] = boca(d["entrada"])
        else:
            ent, d["entrada"] = {**ent, **corta(d["entrada"])}, None
    if isinstance(d["salidas"], dict):
        sal, d["salidas"] = {**sal, **corta(d["salidas"])}, None
    elif isinstance(d["salidas"], list):
        d["salidas"] = [boca(b) for b in d["salidas"]]
    if isinstance(d["anclajes"], dict):
        anc, d["anclajes"] = {**anc, **d["anclajes"]}, None
    return ent, sal, anc


def _colocar(caras, n, paso, altura, lo, hi, rosca, perfil, sup, media=False):
    """n bocas repartidas por igual entre las caras y, en cada cara, en línea a lo largo de su lado mayor."""
    b = _boca({"rosca": rosca}, "Boca", perfil)
    R = b["d_boca"] / 2
    out = []
    reparto = [n // len(caras) + (1 if i < n % len(caras) else 0) for i in range(len(caras))]
    for c, m in zip(caras, reparto):
        eje, s = CARAS[c]
        lat = [k for k in range(3) if k != eje]
        # en las caras laterales, en línea horizontal; arriba y abajo, a lo largo del lado mayor
        u = lat[0] if (2 in lat) else max(lat, key=lambda k: hi[k] - lo[k])
        v = [k for k in lat if k != u][0]
        L = hi[u] - lo[u]
        p = paso if paso else (L / m if m > 1 else 0)
        if m > 1 and (m - 1) * p + 2 * R > L + 1e-6:
            raise ValueError(f"{m} salidas {rosca} cada {p:g} mm no caben en la cara de {NOMBRE_CARA[(eje, s)]} ({L:g} mm)")
        for i in range(m):
            q = [0.0] * 3
            q[eje] = float(hi[eje] if s > 0 else lo[eje])
            q[u] = float((lo[u] + hi[u]) / 2 + (i - (m - 1) / 2) * p)
            q[v] = float((lo[v] + hi[v]) / 2)
            if v == 2:
                # bocas laterales: tan bajas como se pueda, para apoyarse en la placa; a media altura si hay otra por abajo
                q[2] = float(lo[2] + altura if altura is not None else (lo[2] + hi[2]) / 2 if media else lo[2] + R + 3)
            dir_ = [0.0] * 3
            dir_[eje] = float(s)
            out.append({"pos": q, "dir": dir_, "rosca": rosca, **({"altura_libre": True} if v == 2 and altura is None else {})})
    if any(b.get("altura_libre") for b in out):
        sup.append("Altura de las bocas laterales no indicada: la elige EVEREST")
    if not paso and n > 1:
        sup.append("Separación de las salidas no indicada: repartidas por igual")
    return out


def _anclajes(n, t, lo, hi, bocas, obst, sup):
    r = fab.TORNILLOS[t][1] / 2 + 3.5
    x0, x1, y0, y1 = lo[0] + r, hi[0] - r, lo[1] + r, hi[1] - r
    if n <= 0:
        return []
    if n == 1:
        c = [((lo[0] + hi[0]) / 2, y0)]
    elif n == 2:
        c = [(x0, y0), (x1, y1)]
    elif n == 3:
        c = [(x0, y0), (x1, y0), ((lo[0] + hi[0]) / 2, y1)]
    elif n == 4:
        dx = 0.18 * (hi[0] - lo[0])
        c = [(x0 + dx, y0), (x1 - dx, y0), (x0 + dx, y1), (x1 - dx, y1)]
    else:
        raise ValueError("De momento se colocan solos hasta 4 anclajes; para más, da sus posiciones")
    return [{"pos": [float(x), float(y), float(lo[2])], "tornillo": t, "auto": True} for x, y in c]
