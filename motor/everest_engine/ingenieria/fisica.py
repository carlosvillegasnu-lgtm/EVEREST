"""Reglas de física del manifold: diámetros, pérdidas de carga y espesores."""
import math

from ..network import churchill
from .reglas import regla

IDELCHIK = "Idelchik, Handbook of Hydraulic Resistance, diagrama 6-1 (codo suave)"


@regla("FIS-01", "dimensiona", "Diámetro por velocidad", "d = √(4Q / (π·v))", "Continuidad", unidad="mm")
def diametro_por_velocidad(q_m3_s, v):
    return math.sqrt(4 * q_m3_s / (math.pi * v)) * 1000


@regla("FIS-02", "dimensiona", "Pérdida por rozamiento", "Δp = f·(L/d)·ρv²/2, con f de Churchill",
       "Churchill, Chem. Eng. 1977 (laminar, transición y turbulento)", "ks/d ≤ 0,05", "CFD", "Pa",
       valida=lambda v, ks, d, **k: ks / d <= 0.05 + 1e-9)
def perdida_rozamiento(q_m3_s, d, L, rho, mu, ks):
    D, A = d / 1000, math.pi * (d / 1000) ** 2 / 4
    v = q_m3_s / A
    return churchill(rho * v * D / mu, ks / d) * L / d * rho * v * v / 2


@regla("FIS-03", "dimensiona", "Pérdida en un codo suave", "ζ = A(δ)·0,21/√(R/d)", IDELCHIK, "R/d ≥ 1, turbulento", "CFD", "ζ",
       valida=lambda v, r_d, **k: r_d >= 0.99)
def zeta_codo(angulo, r_d):
    a = 0.9 * math.sin(math.radians(angulo)) if angulo <= 70 else 0.9 * math.sin(math.radians(70)) + (angulo - 70) / 20 * (1 - 0.9 * math.sin(math.radians(70)))
    return a * 0.21 / math.sqrt(r_d)


@regla("FIS-04", "dimensiona", "Pérdida en una bifurcación", "Δp = ½ρ·[(v₁² + v₂² − 2·v₁·v₂·cos δ) + z·v₁²]",
       "Idelchik, diagrama 7-15 y siguientes (división de caudal, A' = 1); z empieza en 0 y lo corrige el CFD", "división de caudal, 0° ≤ δ ≤ 135°", "CFD", "Pa",
       valida=lambda v, angulo, **k: angulo <= 135.5)
def perdida_nudo(v1, v2, angulo, rho, z=0.0):
    return rho / 2 * (v1 * v1 + v2 * v2 - 2 * v1 * v2 * math.cos(math.radians(angulo)) + z * v1 * v1)


@regla("FIS-05", "dimensiona", "Tensión admisible", "σ_adm = min(σ_y / S, σ_u / (1,5·S))",
       "Coeficiente de seguridad del encargo sobre el límite elástico y la rotura", "T ≤ T_max del material", "", "MPa",
       valida=lambda v, T, T_max, **k: T <= T_max)
def tension_admisible(sy, su, seguridad, T, T_max):
    return min(sy / seguridad, su / (1.5 * seguridad))


@regla("FIS-06", "forma", "Espesor por presión", "t = r·(1/√(1 − √3·K·p/σ_adm) − 1)",
       "Lamé, tubo de pared gruesa con extremos cerrados, von Mises en la cara interior; K = concentración (1 en tramos rectos)",
       "√3·K·p < 0,9·σ_adm", "FEA", "mm", valida=lambda v, p, sigma_adm, K, **k: math.sqrt(3) * K * p < 0.9 * sigma_adm)
def espesor_por_presion(p, r, sigma_adm, K):
    x = min(math.sqrt(3) * K * p / sigma_adm, 0.9)
    return r * (1 / math.sqrt(1 - x) - 1)


@regla("FIS-07", "comprueba", "Velocidad en los canales", "v = 4Q/(πd²) ≤ v_max", "Límite del encargo", unidad="m/s",
       valida=lambda v, v_max, **k: v <= v_max * 1.001)
def velocidad(q_m3_s, d, v_max):
    return q_m3_s / (math.pi * (d / 1000) ** 2 / 4)


@regla("FIS-08", "limita", "Relación de áreas en una bifurcación", "AR = Σ A_ramas / A_tronco ≤ AR_max",
       "Jiang et al., Int. J. Low-Carbon Tech. 17 (2022) 1271: la uniformidad mejora al bajar AR. El límite de 1 (el fluido no se frena en el nudo) es "
       "un criterio de EVEREST, visto en su propio CFD: con AR = 1,5 el reparto saltaba de una vuelta a otra", "división de caudal turbulento", "CFD", "",
       valida=lambda v, ar_max, **k: v <= ar_max * 1.02)
def relacion_areas(d_tronco, d_ramas, ar_max):
    return sum(x * x for x in d_ramas) / d_tronco ** 2
