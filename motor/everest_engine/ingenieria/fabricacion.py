"""Perfil de fabricación: lo primero que se decide. Todo lo que viene después lo lee de aquí.

Cada dato lleva su fuente. «Práctica habitual» quiere decir que no se ha contrastado con una norma o una ficha concreta:
sirve para predimensionar y hay que sustituirlo por los valores de la máquina real.
"""
import math

import numpy as np

from .reglas import regla

HABITUAL = "Práctica habitual en LPBF, sin contrastar con una norma: sustituir por el valor de la máquina"
GUIA = "Guía de diseño L-PBF de MakerVerse (makerverse.com/resources/the-laser-powder-bed-fusion-l-pbf-design-guide)"
RUGOSIDAD = "Appl. Sci. 2021, 11, 4304 (canales LPBF de AlSi10Mg medidos: Pa media 41,4 µm; ks ≈ 5,2·Ra, Hummel et al.)"
NOMINAL = "Valor nominal de la tabla de materiales de EVEREST (fichas públicas); el del lote real puede variar"
EOS_AL = "Ficha EOS Aluminium AlSi10Mg, aliviado 90 min a 270 °C (eos.info)"

# sy, su: MPa en la dirección más débil; T_max: hasta dónde valen estos datos sin corregir por temperatura
MATERIALES = {
    "alsi10mg": dict(nombre="AlSi10Mg", rho=2.67, E=70000.0, nu=0.33, sy=200.0, su=310.0, k=120.0, alpha=21.0, T_max=80.0, fuente=EOS_AL),
    "ss316l": dict(nombre="Acero 316L", rho=7.99, E=193000.0, nu=0.30, sy=290.0, su=500.0, k=16.3, alpha=16.0, T_max=100.0, fuente=NOMINAL),
    "ti64": dict(nombre="Ti-6Al-4V", rho=4.43, E=113800.0, nu=0.342, sy=880.0, su=950.0, k=6.7, alpha=8.6, T_max=100.0, fuente=NOMINAL),
    "in718": dict(nombre="Inconel 718", rho=8.19, E=200000.0, nu=0.294, sy=1030.0, su=1240.0, k=11.4, alpha=13.0, T_max=450.0, fuente=NOMINAL),
    "in625": dict(nombre="Inconel 625", rho=8.44, E=205000.0, nu=0.308, sy=450.0, su=800.0, k=9.8, alpha=12.8, T_max=300.0, fuente=NOMINAL),
    "ph174": dict(nombre="Acero 17-4 PH", rho=7.8, E=197000.0, nu=0.27, sy=1000.0, su=1100.0, k=18.3, alpha=10.8, T_max=200.0, fuente=NOMINAL),
    "al6082": dict(nombre="Aluminio 6082-T6", rho=2.70, E=70000.0, nu=0.33, sy=250.0, su=290.0, k=170.0, alpha=23.0, T_max=80.0, fuente=NOMINAL),
}

PROCESOS = {
    "lpbf": dict(
        nombre="Fusión láser en lecho de polvo (LPBF)", placa=(250.0, 250.0, 300.0), angulo_min=45.0, pared_min=1.0, canal_min=2.0,
        d_circular_max=8.0, sobrematerial=0.5, rugosidad_um=41.4, ks_por_ra=5.2, holgura_borde=5.0, espesor_alma=3.0,
        velocidad_cm3_h=25.0,
        fuentes=dict(angulo_min=GUIA, d_circular_max=GUIA, rugosidad_um=RUGOSIDAD, ks_por_ra=RUGOSIDAD, pared_min=HABITUAL,
                     canal_min=HABITUAL, sobrematerial=HABITUAL, espesor_alma=HABITUAL, placa="Máquina genérica de 250 × 250 × 300 mm",
                     velocidad_cm3_h=HABITUAL)),
    "cnc": dict(
        nombre="Mecanizado en 3 ejes a partir de bloque", placa=(500.0, 400.0, 300.0), pared_min=3.0, canal_min=3.0, esbeltez_max=20.0,
        rugosidad_um=3.2, ks_por_ra=5.86, sobrematerial=0.0, velocidad_cm3_h=0.0,
        fuentes=dict(pared_min="Práctica habitual entre taladros, sin contrastar", esbeltez_max="Práctica habitual para broca larga, sin contrastar",
                     rugosidad_um="Taladrado normal, Ra 3,2 µm", ks_por_ra="Adams, Grant y Watson 2012: ks = 5,863·Ra en superficies mecanizadas", canal_min="Práctica habitual, sin contrastar",
                     placa="Centro de mecanizado genérico")),
}

BROCAS = [3, 3.3, 3.5, 4, 4.2, 4.5, 5, 5.5, 6, 6.5, 6.8, 7, 7.5, 8, 8.5, 9, 9.5, 10, 10.2, 10.5, 11, 11.5, 12, 12.5, 13, 14, 15, 16, 17, 18, 19, 20, 22, 24, 25, 26, 28, 30, 32]

# rosca cilíndrica G (ISO 228-1): diámetro mayor, taladro previo; profundidad útil habitual del racor
ROSCAS_G = {"G1/8": (9.728, 8.8, 9.0), "G1/4": (13.157, 11.8, 12.0), "G3/8": (16.662, 15.25, 12.0), "G1/2": (20.955, 19.0, 14.0),
            "G3/4": (26.441, 24.5, 16.0), "G1": (33.249, 30.75, 18.0)}
# taladro pasante, serie media (ISO 273) y cabeza del tornillo cilíndrico (ISO 4762)
TORNILLOS = {"M4": (4.5, 7.0), "M5": (5.5, 8.5), "M6": (6.6, 10.0), "M8": (9.0, 13.0), "M10": (11.0, 16.0), "M12": (13.5, 18.0)}


TOLERANCIA_ESPACIO = 0.2                # mm que la pieza puede asomar del espacio pedido


def perfil(proceso, material, cambios=None):
    """Perfil completo del encargo: proceso + material + lo que el usuario haya cambiado."""
    if proceso not in PROCESOS:
        raise ValueError(f"Proceso desconocido «{proceso}» (disponibles: {', '.join(PROCESOS)})")
    if material not in MATERIALES:
        raise ValueError(f"Material desconocido «{material}» (disponibles: {', '.join(MATERIALES)})")
    p = {**PROCESOS[proceso], "proceso": proceso, "material": material, "mat": MATERIALES[material]}
    p["fuentes"] = dict(p["fuentes"])
    for k, v in (cambios or {}).items():
        if k not in p or k in ("fuentes", "mat", "proceso", "material", "nombre"):
            raise ValueError(f"El perfil de fabricación no tiene «{k}»")
        p[k] = tuple(map(float, v)) if k == "placa" else float(v)
        p["fuentes"][k] = "Dado en el encargo"
    return p


# ---------------------------------------------------------------- reglas de fabricación

@regla("FAB-01", "forma", "Sección del canal según su inclinación",
       "círculo si la inclinación ≥ ángulo mínimo o d ≤ d_circular_max; si no, gota con techo al ángulo mínimo", GUIA,
       "canales de LPBF", "Análisis de voladizos de la pieza generada")
def seccion_canal(inclinacion, d, angulo_min, d_circular_max):
    return "circulo" if inclinacion >= angulo_min - 0.5 or d <= d_circular_max + 1e-6 else "gota"


@regla("FAB-02", "limita", "Pared mínima fabricable", "t = max(t_calculada, pared_min)", "Perfil de fabricación", unidad="mm")
def pared_fabricable(t_calculada, pared_min):
    return max(t_calculada, pared_min)


@regla("FAB-03", "limita", "Canal mínimo que se puede vaciar de polvo o taladrar", "d = max(d, canal_min)", "Perfil de fabricación", unidad="mm")
def canal_minimo(d, canal_min):
    return max(d, canal_min)


@regla("FAB-04", "dimensiona", "Rugosidad equivalente para la pérdida de carga", "ks = (ks/Ra) · Ra", "LPBF: " + RUGOSIDAD + ". Mecanizado: Adams et al. 2012",
       "canales de LPBF de 1 a 9 mm; en otros, orientativo", "CFD con pared rugosa", "mm")
def rugosidad_equivalente(rugosidad_um, ks_por_ra):
    return rugosidad_um * ks_por_ra / 1000.0


@regla("FAB-05", "forma", "Taladro piloto impreso bajo la rosca",
       "eje vertical: d_piloto = d_taladro − 2·sobrematerial; eje horizontal: además, el vértice de la gota queda dentro del taladro final",
       "Geometría: el vértice de una gota de radio r queda a r/cos(ángulo mínimo)", unidad="mm", valida=lambda v, **k: v > 0)
def taladro_piloto(d_taladro, sobrematerial, horizontal, angulo_min):
    r = d_taladro / 2 - sobrematerial
    if horizontal and 2 * r > 8.0:
        r *= math.cos(math.radians(angulo_min))
    return 2 * r


@regla("FAB-06", "limita", "La pieza cabe en la máquina", "dimensiones + holgura ≤ volumen útil", "Perfil de fabricación", unidad="mm de margen",
       valida=lambda v, **k: v >= 0)
def cabe_en_maquina(dx, dy, dz, px, py, pz, holgura):
    a, b = sorted((dx, dy)), sorted((px, py))
    return min(b[0] - a[0] - 2 * holgura, b[1] - a[1] - 2 * holgura, pz - dz)


@regla("FAB-07", "limita", "Profundidad de taladrado", "L/d ≤ esbeltez máxima", "Práctica habitual para broca larga, sin contrastar", "taladros rectos",
       valida=lambda v, esbeltez_max, **k: v <= esbeltez_max)
def esbeltez_taladro(L, d, esbeltez_max):
    return L / d


@regla("FAB-08", "dimensiona", "Pletina de anclaje", "h = max(d_tornillo, 3·pared_min); disco = cabeza + 7 mm", "Práctica habitual, sin contrastar; la revisa el FEA", unidad="mm")
def pletina(d_tornillo, pared_min):
    return max(d_tornillo, 3 * pared_min)


@regla("FAB-09", "limita", "Canal en una boca horizontal", "d ≤ max(d_circular_max, 2·(d_taladro/2 − sobrematerial)·cos(ángulo mínimo))",
       "Geometría: el techo en gota del canal no puede asomar en la rosca", unidad="mm")
def canal_en_boca_horizontal(d_taladro, sobrematerial, d_circular_max, angulo_min):
    return max(min(d_circular_max, d_taladro - 1.0), 2 * (d_taladro / 2 - sobrematerial) * math.cos(math.radians(angulo_min)) - 0.1)


def orientaciones():
    """Rotaciones del encargo a la placa: cada una pone hacia arriba una de las seis direcciones."""
    out = []
    for eje in range(3):
        for s in (1, -1):
            up = np.zeros(3)
            up[eje] = s
            x = np.zeros(3)
            x[(eje + 1) % 3] = 1
            if eje == 2:
                x = np.array([1.0, 0, 0])
            y = np.cross(up, x)
            out.append((("+" if s > 0 else "−") + "XYZ"[eje], np.stack([x, y, up])))
    # la orientación en la que está dibujado el encargo, primero
    return sorted(out, key=lambda o: o[0] != "+Z")
