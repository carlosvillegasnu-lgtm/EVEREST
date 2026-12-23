"""Informe de un diseño: qué se pidió, qué reglas han decidido cada medida, qué dice la simulación y qué queda sin comprobar."""
import html
import json

from . import croquis
from .reglas import CATALOGO

CSS = """body{font:15px/1.5 system-ui,Segoe UI,sans-serif;color:#22262c;max-width:1040px;margin:32px auto;padding:0 20px}h1{font-size:26px;margin:0 0 4px}
h2{font-size:18px;margin:34px 0 8px;border-bottom:1px solid #d9dde3;padding-bottom:4px}table{border-collapse:collapse;width:100%;font-size:13.5px;margin:8px 0}
th,td{text-align:left;padding:5px 8px;border-bottom:1px solid #e6e9ee;vertical-align:top}th{color:#5b626c;font-weight:600}th.n,td.n{text-align:right;font-variant-numeric:tabular-nums}
.ok{color:#1a7f4b;font-weight:600}.no{color:#b3261e;font-weight:600}.s{color:#8a6d1f}.av{background:#fff7e6;border-left:3px solid #d9a521;padding:8px 12px;margin:8px 0}
small{color:#5b626c}"""


def _n(v, d=2):
    if v is None:
        return "–"
    if isinstance(v, bool):
        return "sí" if v else "no"
    if isinstance(v, (int, float)):
        if 1e4 <= abs(v) < 1e7:
            return f"{v:,.0f}".replace(",", "\u202f")          # 34 000
        return (f"{v:.{d}f}" if abs(v) < 1e4 else f"{v:.3g}").replace(".", ",")
    return html.escape(str(v))


def _si(b):
    if b is None or isinstance(b, str):
        return b or "sin comprobar"
    return '<span class="ok">cumple</span>' if b else '<span class="no">no cumple</span>'


def html_de(enc, d, recorrido=None):
    """d: el resultado del servicio (ficha, historial, fea, cfd, impresion, reglas, avisos)."""
    e = html.escape
    h = [f"<!doctype html><html lang=es><meta charset=utf-8><title>{e(enc['nombre'])} · informe EVEREST</title><style>{CSS}</style><h1>{e(enc['nombre'])}</h1>",
         f"<p>Generado por EVEREST a partir de texto o croquis, sin CAD. Trazado «{e(d['topologia'])}», orientación {e(d['orientacion']['nombre'])} ({e(d['orientacion']['motivo'])}).</p>"]
    est = d.get("estado", {})
    if est:
        h.append("<h2>Resultado</h2><table>" + "".join(f"<tr><td>{e(q)}</td><td>{e(v)}</td><td>{_si(c)}</td></tr>" for q, v, c in est) + "</table>")
    for a in d.get("avisos", []):
        h.append(f'<div class="av">{e(a)}</div>')
    h.append("<h2>Lo que se pidió</h2>" + croquis.svg(enc, recorrido))
    h.append("<table>" + "".join(f"<tr><td>{e(f['que'])}</td><td>{e(f['valor'])}</td><td class=s>{'supuesto' if f['supuesto'] else ''}</td></tr>" for f in croquis.resumen(enc)) + "</table>")
    if enc["supuestos"]:
        h.append("<p><b>Supuestos</b> (no estaban en el encargo): " + "; ".join(e(s) for s in enc["supuestos"]) + ".</p>")
    g = d["ficha"]
    h.append(f"<h2>Geometría</h2><p>Un solo sólido válido: {g['caras_exactas']} caras exactas ({_n(g['area_exacta_pct'], 1)} % de la superficie) y {g['caras_nurbs']} parches NURBS en los nudos. "
             f"Volumen {_n(g['volumen_mm3'] / 1000, 1)} cm³.</p>")
    if d.get("nudos"):
        h.append("<table><tr><th>Nudo (implícito → NURBS)<th class=n>Parches<th class=n>Desviación máx.<th class=n>Desviación p95<th class=n>Quiebro máx. entre parches</tr>" + "".join(
            f"<tr><td>{e(n['nombre'])}<td class=n>{n['parches']}<td class=n>{_n(n['desviacion_max_mm'], 3)} mm<td class=n>{_n(n['desviacion_p95_mm'], 3)} mm<td class=n>{_n(n['angulo_max_grados'], 1)}°</tr>" for n in d["nudos"]) + "</table>")
    if d.get("historial"):
        h.append("<h2>Vueltas del bucle</h2><table><tr><th>Vuelta<th>Diámetros (mm)<th>Espesores (mm)<th class=n>Masa<th class=n>Tensión máx.<th class=n>Desvío de reparto<th class=n>Pérdida<th></tr>")
        for x in d["historial"]:
            h.append(f"<tr><td>{x['vuelta']}<td>{' · '.join(_n(v, 1) for v in x['diametros_mm'])}<td>{' · '.join(_n(v, 1) for v in x['espesores_mm'])}<td class=n>{_n(x['masa_g'], 0)} g"
                     f"<td class=n>{_n(x.get('tension_mpa'), 0)} MPa<td class=n>{_n(x.get('desviacion_reparto_pct'), 1)} %<td class=n>{_n(x['perdida_corregida_pa'] / 1e5, 3) if 'perdida_corregida_pa' in x else '–'} bar<td>{_si(x['cumple'])}</tr>")
        h.append("</table>")
    f = d.get("fea")
    if f:
        h.append(f"<h2>Resistencia (FEA)</h2><p>Presión de {_n(enc['presion_bar'], 0)} bar en todas las caras mojadas y empuje de los racores. Tetraedros cuadráticos, {_n(f['elementos'], 0)} elementos de {_n(f['h_mm'], 1)} mm. "
                 f"Tensión admisible {_n(f['sigma_adm_mpa'], 0)} MPa. Se compara el valor que supera el 99,9 % del volumen de cada zona: el pico de una arista viva depende de la malla.</p>")
        h.append("<table><tr><th>Zona<th class=n>99,9 %<th class=n>Pico de malla</tr>" + "".join(f"<tr><td>{e(z)}<td class=n>{_n(v['p999'], 0)} MPa<td class=n>{_n(v['max'], 0)} MPa</tr>" for z, v in sorted(f["zonas"].items(), key=lambda x: -x[1]["p999"])) + "</table>")
    c = d.get("cfd")
    if c:
        h.append(f"<h2>Caudales (CFD)</h2><p>OpenFOAM, {e(c['regimen'])}, {_n(c['celdas'], 0)} celdas de {_n(c['h_mm'], 2)} mm, pared rugosa. Balance de masa: {_n(c['error_masa_pct'], 2)} %. Cambio en la parte final: {_n(c['variacion_final_pct'], 1)} %. "
                 + (f"En un tubo recto de control, con la misma celda, el CFD da un {_n(abs(c['sesgo_rozamiento']) * 100, 0)} % {'menos' if c['sesgo_rozamiento'] < 0 else 'más'} de rozamiento que la correlación de Churchill; la pérdida de carga ya lo descuenta. " if "sesgo_rozamiento" in c else "")
                 + "La pérdida va de la presión total a la entrada a la estática en las salidas y no incluye los racores.</p>")
        h.append("<table><tr><th>Salida<th class=n>Caudal<th class=n>Parte</tr>" + "".join(f"<tr><td>{e(b['nombre'])}<td class=n>{_n(q)} L/min<td class=n>{_n(r * 100, 1)} %</tr>" for b, q, r in zip(enc["salidas"], c["salidas_l_min"], c["reparto"])) + "</table>")
        if len(c.get("mallas") or []) > 1:
            h.append(f"<p>Contrastado con {len(c['mallas'])} mallas; vale la mediana. Entre ellas el reparto se mueve ±{_n(c['incertidumbre_reparto_pct'], 1)} %.</p><table><tr><th>Celda<th class=n>Celdas<th class=n>Reparto</tr>"
                     + "".join(f"<tr><td>{_n(m['h_mm'], 2)} mm<td class=n>{_n(m['celdas'], 0)}<td class=n>{' · '.join(_n(x * 100, 1) for x in m['reparto'])} %</tr>" for m in c["mallas"]) + "</table>")
    i = d.get("impresion")
    if i and i["tipo"] == "mecanizado":
        filas = [("Bloque de partida", " × ".join(_n(x, 0) for x in i["tamano_mm"]) + " mm"), ("Direcciones de taladrado", str(i["amarres"])), ("Tapones", str(i["tapones"])),
                 ("Material que se quita", _n(i["viruta_cm3"], 0) + " cm³"), ("Pared más fina medida", _n(i["pared_min_real_mm"]) + " mm"),
                 ("Taladros más largos de lo que admite el perfil", ", ".join(i["taladros_largos"]) or "ninguno"), ("Tabiques demasiado finos entre taladros", ", ".join(i["tabiques_finos"]) or "ninguno")]
        h.append("<h2>Mecanizado</h2><table>" + "".join(f"<tr><td>{e(x)}<td class=n>{e(y)}</tr>" for x, y in filas) + "</table>")
    elif i:
        h.append(f"<h2>Impresión</h2><table><tr><td>Superficie que necesitaría soporte<td class=n>{_n(i['voladizo_mm2'], 0)} mm² de {_n(i['area_total_mm2'], 0)}</tr><tr><td>Pared más fina medida<td class=n>{_n(i['pared_min_real_mm'])} mm (99 % por encima de {_n(i['pared_p1_mm'])})</tr>"
                 f"<tr><td>Tamaño impreso<td class=n>{' × '.join(_n(x, 0) for x in i['tamano_mm'])} mm</tr><tr><td>Masa impresa<td class=n>{_n(i['masa_impresa_g'], 0)} g</tr></table>")
    if d.get("taladros"):
        h.append("<h2>Taladros</h2><table><tr><th>Taladro<th class=n>Broca<th class=n>Largo<th class=n>L/d</tr>" + "".join(f"<tr><td>{e(t['nombre'])}<td class=n>{_n(t['d_mm'], 1)}<td class=n>{_n(t['largo_mm'], 1)}<td class=n>{_n(t['largo_mm'] / t['d_mm'], 1)}</tr>" for t in d["taladros"]) + "</table>")
    h.append("<h2>Reglas que han decidido la pieza</h2><table><tr><th>Regla<th>Fórmula<th class=n>Usos<th>Valores<th>Fuente</tr>")
    por = {}
    for u in d["reglas"]:
        por.setdefault(u["regla"], []).append(u)
    for r in sorted(por):
        k = CATALOGO[r]
        vals = [u["valor"] for u in por[r] if isinstance(u["valor"], (int, float)) and not isinstance(u["valor"], bool)]
        txt = (f"{_n(min(vals))} – {_n(max(vals))} {k.unidad}" if vals and max(vals) - min(vals) > 1e-9 else f"{_n(vals[0])} {k.unidad}") if vals else ", ".join(sorted({str(u["valor"]) for u in por[r]}))
        fuera = "" if all(u["valida"] for u in por[r]) else ' <span class="no">fuera de rango</span>'
        h.append(f"<tr><td><b>{r}</b> {e(k.titulo)}{fuera}<td>{e(k.formula)}<td class=n>{len(por[r])}<td>{e(txt)}<td><small>{e(k.fuente)}. Válida: {e(k.rango)}.{' Se comprueba con ' + e(k.comprobada) + '.' if k.comprobada else ''}</small></tr>")
    h.append("</table><h2>Datos del proceso</h2><table>" + "".join(f"<tr><td>{e(a)}<td>{e(str(b))}<td><small>{e(c_)}</small></tr>" for a, b, c_ in d["perfil"]) + "</table>")
    h.append("<h2>Sin comprobar</h2><ul>" + "".join(f"<li>{e(x)}</li>" for x in d["sin_comprobar"]) + "</ul></html>")
    return "".join(h)


def sin_comprobar(proceso):
    return ["Fatiga por ciclos de presión.", "Estanqueidad y fuerza de apriete de los racores."] + (
        [] if proceso == "cnc" else ["Tensiones y deformación de la impresión (EVEREST las calcula aparte, en «Simulación del proceso»)."]) + [
        "Los valores del proceso marcados como «práctica habitual»: hay que sustituirlos por los de la máquina y el material reales.", "Ensayo físico: nada de esto sustituye una prueba de presión."]


def guarda_json(ruta, d):
    with open(ruta, "w", encoding="utf-8") as f:
        json.dump(d, f, ensure_ascii=False, indent=1, default=lambda x: float(x) if hasattr(x, "__float__") else str(x))
