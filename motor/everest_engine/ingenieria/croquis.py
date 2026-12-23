"""El croquis de vuelta: EVEREST dibuja lo que ha entendido para que se confirme antes de generar nada."""
import html

import numpy as np

COL = {"entrada": "#2563c9", "salida": "#d9622b", "anclaje": "#8a6d1f", "obstaculo": "#9b2c4a"}
VISTAS = [("Planta (desde arriba)", 0, 1, 2), ("Alzado (desde delante)", 0, 2, 1), ("Lateral (desde la derecha)", 1, 2, 0)]


def svg(enc, recorrido=None, ancho=980):
    """Tres vistas a escala con cotas. recorrido: polilíneas de los canales ya calculados (en el sistema del encargo)."""
    lo, hi = np.array(enc["espacio"]["min"], float), np.array(enc["espacio"]["max"], float)
    T = hi - lo
    m, sep, tit = 62.0, 84.0, 48.0
    k = min((ancho - 2 * m - sep) / (T[0] + T[1]), 3.2)
    W, H = ancho, tit + T[1] * k + sep + tit * 0.6 + T[2] * k + m * 0.7
    out = [f'<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 {W:.0f} {H:.0f}" font-family="system-ui,Segoe UI,sans-serif" font-size="12" role="img" '
           f'aria-label="Croquis de lo que EVEREST ha entendido">']
    y2 = tit + T[1] * k + sep + tit * 0.6
    orig = [(m, tit), (m, y2), (m + T[0] * k + sep, y2)]
    for (nombre, a, b, c), (ox, oy) in zip(VISTAS, orig):
        def pt(p):
            return ox + (p[a] - lo[a]) * k, oy + (hi[b] - p[b]) * k
        out.append(f'<text x="{ox:.1f}" y="{oy - 34:.1f}" font-weight="600" fill="#30343b">{nombre}</text>')
        out.append(f'<rect x="{ox:.1f}" y="{oy:.1f}" width="{T[a] * k:.1f}" height="{T[b] * k:.1f}" fill="#fafbfc" stroke="#8b929c" stroke-dasharray="5 4"/>')
        # cotas del espacio
        y = oy + T[b] * k + 38
        out.append(f'<text x="{ox + T[a] * k / 2:.1f}" y="{y:.1f}" text-anchor="middle" fill="#5b626c">{T[a]:g} mm</text>')
        out.append(f'<text x="{ox - 46:.1f}" y="{oy + T[b] * k / 2:.1f}" text-anchor="middle" fill="#5b626c" transform="rotate(-90 {ox - 46:.1f} {oy + T[b] * k / 2:.1f})">{T[b]:g} mm</text>')
        for o in enc["obstaculos"]:
            if o.get("tipo") == "caja":
                x0, y1 = pt(o["min"])
                x1, y0 = pt(o["max"])
                out.append(f'<rect x="{x0:.1f}" y="{y0:.1f}" width="{x1 - x0:.1f}" height="{y1 - y0:.1f}" fill="{COL["obstaculo"]}22" stroke="{COL["obstaculo"]}"/>')
            else:
                p = [o["x"], o["y"], lo[2]]
                if c == 2:
                    x, y = pt(p)
                    out.append(f'<circle cx="{x:.1f}" cy="{y:.1f}" r="{o["d"] / 2 * k:.1f}" fill="{COL["obstaculo"]}22" stroke="{COL["obstaculo"]}"/>')
                else:
                    x, _ = pt(p)
                    out.append(f'<rect x="{x - o["d"] / 2 * k:.1f}" y="{oy:.1f}" width="{o["d"] * k:.1f}" height="{T[b] * k:.1f}" fill="{COL["obstaculo"]}22" stroke="{COL["obstaculo"]}"/>')
        for l in recorrido or []:
            pts = " ".join("%.1f,%.1f" % pt(p) for p in l["puntos"])
            out.append(f'<polyline points="{pts}" fill="none" stroke="#2563c9" stroke-opacity=".28" stroke-width="{max(l["d"] * k, 2):.1f}" stroke-linejoin="round" stroke-linecap="round"/>')
        for an in enc["anclajes"]:
            x, y = pt(an["pos"])
            if c == 2:
                out.append(f'<circle cx="{x:.1f}" cy="{y:.1f}" r="{max(an["d_paso"] / 2 * k, 2.5):.1f}" fill="none" stroke="{COL["anclaje"]}" stroke-width="1.6"/>'
                           f'<path d="M{x - 6:.1f} {y:.1f}h12M{x:.1f} {y - 6:.1f}v12" stroke="{COL["anclaje"]}" stroke-width=".8"/>')
        usados = []
        for i, bo in enumerate([enc["entrada"]] + enc["salidas"]):
            col = COL["entrada" if i == 0 else "salida"]
            p, n = np.array(bo["pos"], float), np.array(bo["dir"], float)
            x, y = pt(p)
            R = bo["d_boca"] / 2 * k
            et = "E" if i == 0 else f"S{i}"
            if abs(n[c]) > 0.5:                              # mira hacia la vista: círculo
                oculto = n[c] < 0 if c != 1 else n[c] > 0
                out.append(f'<circle cx="{x:.1f}" cy="{y:.1f}" r="{R:.1f}" fill="{col}1f" stroke="{col}" stroke-width="1.5"{" stroke-dasharray=" + chr(34) + "3 3" + chr(34) if oculto else ""}/>'
                           f'<circle cx="{x:.1f}" cy="{y:.1f}" r="{bo["d_taladro"] / 2 * k:.1f}" fill="none" stroke="{col}"/>')
                q = (round(x), round(y))
                if q not in usados:
                    usados.append(q)
                    out.append(f'<text x="{x:.1f}" y="{y + 4:.1f}" text-anchor="middle" fill="{col}" font-weight="700">{et}</text>')
            else:                                            # de canto: rectángulo hacia dentro y flecha
                dx, dy = n[a], -n[b]
                L = bo["prof"] * k
                x2, y2 = x - dx * L, y - dy * L
                px, py = -dy * R, dx * R
                out.append(f'<path d="M{x + px:.1f} {y + py:.1f}L{x - px:.1f} {y - py:.1f}L{x2 - px:.1f} {y2 - py:.1f}L{x2 + px:.1f} {y2 + py:.1f}Z" fill="{col}1f" stroke="{col}" stroke-width="1.5"/>')
                s = -1 if i == 0 else 1                      # la flecha va con el fluido
                fx, fy = x + dx * (24 if s < 0 else 4), y + dy * (24 if s < 0 else 4)
                out.append(f'<path d="M{fx:.1f} {fy:.1f}l{dx * s * 18:.1f} {dy * s * 18:.1f}" stroke="{col}" stroke-width="2" marker-end="url(#f{0 if i == 0 else 1})"/>')
                q = (round(x), round(y))
                if q not in usados:
                    usados.append(q)
                    out.append(f'<text x="{x2 - dx * 9:.1f}" y="{y2 - dy * 9 + 4:.1f}" text-anchor="middle" fill="{col}" font-weight="700">{et}</text>')
    x, y = m + T[0] * k + sep, tit + 4
    filas = [(COL["entrada"], f'E · entrada {enc["entrada"]["rosca"]}')] + [(COL["salida"], f'S{i + 1} · {b["nombre"]} {b["rosca"]}') for i, b in enumerate(enc["salidas"])]
    if enc["anclajes"]:
        filas.append((COL["anclaje"], f'{len(enc["anclajes"])} anclajes {enc["anclajes"][0]["tornillo"]}' + (" (los coloca EVEREST)" if any(a.get("auto") for a in enc["anclajes"]) else "")))
    if enc["obstaculos"]:
        filas.append((COL["obstaculo"], f'{len(enc["obstaculos"])} obstáculo(s)'))
    for i, (col, t) in enumerate(filas):
        out.append(f'<rect x="{x:.1f}" y="{y + i * 18:.1f}" width="10" height="10" fill="{col}"/><text x="{x + 16:.1f}" y="{y + 9 + i * 18:.1f}" fill="#30343b">{html.escape(t)}</text>')
    out.append('<defs>' + "".join(f'<marker id="f{i}" viewBox="0 0 8 8" refX="6" refY="4" markerWidth="5" markerHeight="5" orient="auto"><path d="M0 0L8 4L0 8Z" fill="{c}"/></marker>'
                                  for i, c in enumerate((COL["entrada"], COL["salida"]))) + "</defs></svg>")
    return "".join(out)


def resumen(enc):
    """Lo entendido, en filas (qué, valor, si se ha supuesto)."""
    from .fabricacion import MATERIALES, PROCESOS
    s = " ".join(enc["supuestos"]).lower()
    T = np.array(enc["espacio"]["max"]) - np.array(enc["espacio"]["min"])
    f = [("Proceso", PROCESOS[enc["proceso"]]["nombre"], False), ("Material", MATERIALES[enc["material"]]["nombre"], "material no" in s),
         ("Fluido", enc["fluido"]["nombre"], "fluido no" in s), ("Caudal", f'{enc["caudal_l_min"]:g} L/min', "caudal no" in s),
         ("Presión", f'{enc["presion_bar"]:g} bar', "presión no" in s), ("Temperatura", f'{enc["temperatura_c"]:g} °C', "temperatura no" in s),
         ("Espacio", f"{T[0]:g} × {T[1]:g} × {T[2]:g} mm", "espacio no" in s),
         ("Salidas", f'{len(enc["salidas"])} de {enc["salidas"][0]["rosca"]}', "número de salidas" in s or "rosca de las salidas" in s),
         ("Entrada", enc["entrada"]["rosca"], "rosca de la entrada" in s or "cara de la entrada" in s),
         ("Reparto", f'igual, ±{enc["reparto_tol_pct"]:g} %' if len({b.get("reparto", 1.0) for b in enc["salidas"]}) == 1 else "a medida, ±%g %%" % enc["reparto_tol_pct"], enc["reparto_tol_pct"] == 5.0),
         ("Seguridad", f'{enc["seguridad"]:g} sobre el límite elástico', enc["seguridad"] == 2.0)]
    if enc["perdida_max_bar"]:
        f.append(("Pérdida máxima", f'{enc["perdida_max_bar"]:g} bar', False))
    return [{"que": a, "valor": b, "supuesto": c} for a, b, c in f]
