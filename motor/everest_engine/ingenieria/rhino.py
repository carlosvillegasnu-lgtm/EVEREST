"""Rhino y Grasshopper en segundo plano. Opcional: sin Rhino, EVEREST hace lo mismo con sus propios medios.

EVEREST arranca un Rhino propio (otra ventana, minimizada; no toca el que tenga abierto el usuario), le hace ejecutar
puente_rhino.py y le habla por un puerto local, una orden JSON por línea. Se cierra con EVEREST o tras un rato sin uso.
"""
import glob
import json
import os
import secrets
import shutil
import socket
import struct
import subprocess
import tempfile
import threading
import time

import numpy as np

from ..trace import span

LIB = "Rhino"
_candado = threading.Lock()
_puente = None


def ejecutable():
    """Ruta de Rhino.exe, o None si no está instalado. EVEREST_RHINO manda; «no» lo desactiva."""
    r = os.environ.get("EVEREST_RHINO", "")
    if r.lower() in ("no", "0"):
        return None
    if r and os.path.exists(r):
        return r
    if os.name != "nt":
        return None
    import winreg
    for v in ("8.0", "7.0"):
        try:
            with winreg.OpenKey(winreg.HKEY_LOCAL_MACHINE, rf"SOFTWARE\McNeel\Rhinoceros\{v}\Install") as k:
                p = os.path.join(winreg.QueryValueEx(k, "Path")[0], "Rhino.exe")
                if os.path.exists(p):
                    return p
        except OSError:
            pass
    for v in ("Rhino 8", "Rhino 7"):
        p = os.path.join(os.environ.get("ProgramFiles", r"C:\Program Files"), v, "System", "Rhino.exe")
        if os.path.exists(p):
            return p
    return None


class Puente:
    def __init__(self, arranque_s=120.0, espera_min=20.0):
        exe = ejecutable()
        if exe is None:
            raise ValueError("Rhino no está instalado en este equipo")
        for v in glob.glob(os.path.join(tempfile.gettempdir(), "everest-rhino-*")):     # restos de sesiones cortadas
            if time.time() - os.path.getmtime(v) > 86400:
                shutil.rmtree(v, ignore_errors=True)
        self.carpeta = tempfile.mkdtemp(prefix="everest-rhino-")
        self.testigo = secrets.token_hex(16)
        with open(os.path.join(os.path.dirname(__file__), "puente_rhino.py"), encoding="utf-8") as f:
            s = f.read()
        for a, b in (("@CARPETA@", self.carpeta), ("@TESTIGO@", self.testigo), ("@PADRE@", str(os.getpid())), ("@ESPERA@", str(espera_min))):
            s = s.replace(a, b)
        guion = os.path.join(self.carpeta, "puente.py")
        with open(guion, "w", encoding="utf-8") as f:
            f.write(s)
        with span(LIB, "arrancar Rhino en segundo plano"):
            self.proc = subprocess.Popen(orden_arranque(exe, guion), stdin=subprocess.DEVNULL, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
            listo, t0 = os.path.join(self.carpeta, "listo.json"), time.time()
            while not os.path.exists(listo):
                if time.time() - t0 > arranque_s:
                    self.proc.kill()
                    raise ValueError("Rhino no ha arrancado a tiempo. Ábrelo una vez a mano: puede estar pidiendo la licencia")
                time.sleep(0.2)
        with open(listo, encoding="utf-8") as f:
            self.puerto = json.load(f)["puerto"]
        self.s = socket.create_connection(("127.0.0.1", self.puerto), timeout=30)
        self.f = self.s.makefile("r", encoding="utf-8", newline="\n")
        self.info = self.pide("ping")

    def pide(self, orden, datos=None, limite_s=600.0):
        self.s.settimeout(limite_s)
        with span(LIB, orden):
            self.s.sendall((json.dumps({"testigo": self.testigo, "orden": orden, "datos": datos or {}}) + "\n").encode("utf-8"))
            linea = self.f.readline()
        if not linea:
            raise ConnectionError("Rhino se ha cerrado")
        r = json.loads(linea)
        if not r["ok"]:
            raise ValueError("Rhino: " + r["error"])
        return r["resultado"]

    def cierra(self):
        try:
            self.pide("fin", limite_s=10)
        except (OSError, ValueError):
            pass
        self.s.close()
        shutil.rmtree(self.carpeta, ignore_errors=True)


def orden_arranque(exe, guion):
    if os.name != "nt":                                      # pruebas con un Rhino de mentira
        return [exe, guion]
    return f'"{exe}" /nosplash /notemplate /runscript="-_RunPythonScript (""{guion}"")"' if " " in guion else f'"{exe}" /nosplash /notemplate /runscript="-_RunPythonScript {guion}"'


def puente():
    """El Rhino de EVEREST; lo arranca la primera vez y lo repone si se ha cerrado."""
    global _puente
    with _candado:
        if _puente is not None:
            try:
                _puente.pide("ping", limite_s=30)
                return _puente
            except (OSError, ValueError):
                _puente = None
        _puente = Puente()
        import atexit
        atexit.register(_puente.cierra)
        return _puente


def pide(orden, datos=None, limite_s=600.0):
    return puente().pide(orden, datos, limite_s)


# ---------------------------------------------------------------- nudos: del implícito a NURBS con QuadRemesh y SubD

def malla_del_campo(f, lo, hi, g):
    """Malla cerrada de triángulos sobre f = 0, con los vértices llevados a la superficie."""
    from .. import rebuild
    lo = np.asarray(lo, float) - 3 * g
    n = np.ceil((np.asarray(hi, float) + 3 * g - lo) / g).astype(int) + 1
    ejes = [lo[i] + g * np.arange(n[i]) for i in range(3)]
    zz, yy, xx = np.meshgrid(ejes[2], ejes[1], ejes[0], indexing="ij")
    V, Q = rebuild._surface_nets(rebuild._well_composed(f(np.stack([xx, yy, zz], -1))), lo, g)
    e = 0.02 * g
    for _ in range(4):
        v = f(V)
        G = np.stack([(f(V + d) - f(V - d)) / (2 * e) for d in np.eye(3) * e], 1)
        V = V - np.clip(v / np.maximum((G * G).sum(1), 0.05), -g / 2, g / 2)[:, None] * G
    a, b, c, d = Q.T
    corta = np.linalg.norm(V[a] - V[c], axis=1) <= np.linalg.norm(V[b] - V[d], axis=1)
    T = np.concatenate([np.where(corta[:, None], np.stack([a, b, c], 1), np.stack([a, b, d], 1)), np.where(corta[:, None], np.stack([a, c, d], 1), np.stack([b, c, d], 1))])
    return V, T


def escribe_malla(ruta, V, T):
    with open(ruta, "wb") as f:
        f.write(b"EVM1" + struct.pack("<II", len(V), len(T)) + np.asarray(V, "<f4").tobytes() + np.asarray(T, "<u4").tobytes())
    return ruta


def prepara_nudo(t):
    """Campo del nudo, su caja y el corte por la placa, igual que en nudos.nudo."""
    from . import nudos
    tramos, k, parche, tol, suelo = t[:5]
    P = np.array([x[e] for x in tramos for e in ("a", "b")], float)
    R = np.array([x[r] for x in tramos for r in ("ra", "rb")], float) * 1.45
    lo, hi = (P - R[:, None]).min(0), (P + R[:, None]).max(0)
    f = nudos.campo(tramos, k)
    corta = suelo is not None and lo[2] < suelo + 0.5
    if corta:
        fondo, g = suelo - 1.5 * parche, f
        lo[2] = fondo
        f = lambda X: nudos._corte_suave(g(X), fondo - X[..., 2], parche)
    return f, lo, hi, corta


def ficha(forma, f, tramos, suelo):
    """Mide la superficie de verdad: desviación respecto al campo y quiebro entre caras vecinas, en la zona que queda a la vista."""
    from . import nudos, union
    T, N, I, _ = union.teselar(union.Pieza(forma, "nudo"), 0.01, 0.1)
    X = T.reshape(-1, 3)
    v = nudos.a_la_vista(X, tramos, suelo)
    d = np.abs(f(X))
    # quiebro: normales de caras distintas en el mismo punto
    clave = np.round(X, 4)
    _, inv = np.unique(clave, axis=0, return_inverse=True)
    n, cara = N.reshape(-1, 3), np.repeat(I, 3)
    o = np.argsort(inv.ravel(), kind="stable")
    inv_o = inv.ravel()[o]
    corte = np.flatnonzero(np.diff(inv_o)) + 1
    ang = []
    for g in np.split(o, corte):
        g = g[v[g]]
        if len(g) < 2 or len(set(cara[g])) < 2:
            continue
        m = n[g]
        ang.append(np.degrees(np.arccos(np.clip((m @ m.T).min(), -1, 1))))
    ang = np.array(ang or [0.0])
    aviso = "" if d[v].max() < 0.3 and ang.max() < 12 else f"superficie mejorable: desviación {d[v].max():.2f} mm, arista de {ang.max():.0f}°"
    return {"parches": int(I.max()) + 1, "piezas": 1, "desviacion_max_mm": float(d[v].max()), "desviacion_p95_mm": float(np.percentile(d[v], 95)),
            "desviacion_max_oculta_mm": float(d[~v].max()) if (~v).any() else 0.0, "angulo_max_grados": float(ang.max()), "angulo_p95_grados": float(np.percentile(ang, 95)), "aviso": aviso}


def _pide_nudos(ordenes):
    from .union import SinSolido
    try:
        return pide("nudos", {"nudos": ordenes})
    except ValueError as e:
        if str(e).startswith("Rhino: "):                     # la remalla ha fallado con esta forma; que no arranque es otra cosa
            raise SinSolido(str(e)) from e
        raise


def nudos_con(lista, finura=1.0, lado=0.63):
    """Constructor de nudos para manifold.disenar. Misma forma (el mismo campo); solo cambia quién la convierte en NURBS. El nudo que
    no salga bastante fiel se repite con el parche más pequeño y se queda el mejor."""
    from .. import brep
    with tempfile.TemporaryDirectory(prefix="everest-nudos-", ignore_cleanup_errors=True) as carpeta:
        campos, mallas = [], []
        for i, t in enumerate(lista):
            campos.append(prepara_nudo(t))
            f, lo, hi, _ = campos[-1]
            with span("EVEREST", "malla fina del campo"):
                V, T = malla_del_campo(f, lo, hi, t[2] / 5)
            mallas.append(escribe_malla(os.path.join(carpeta, f"{i}.evm"), V, T))
        out, faltan = {}, list(range(len(lista)))
        for q in (1.0, 0.85, 0.72):
            r = _pide_nudos([{"malla": mallas[i], "lado": q * finura * lado * lista[i][2], "salida": os.path.join(carpeta, f"{i}.stp"), "nombre": lista[i][5]} for i in faltan])
            for i, x in zip(faltan, r["nudos"]):
                f, _, _, _ = campos[i]
                s = brep.import_step(os.path.join(carpeta, f"{i}.stp"))
                fi = {**ficha(s, f, lista[i][0], lista[i][4]), "con": "Rhino", "rhino": x}
                if i not in out or fi["desviacion_max_mm"] < out[i][1]["desviacion_max_mm"]:
                    out[i] = (s, fi)
            faltan = [i for i in faltan if out[i][1]["aviso"]]
            if not faltan:
                break
    return [(corta_placa(out[i][0], lo, hi, lista[i][4]) if corta else out[i][0], out[i][1]) for i, (_, lo, hi, corta) in enumerate(campos)]


def corta_placa(s, lo, hi, suelo):
    from OCP.BRepAlgoAPI import BRepAlgoAPI_Cut
    from OCP.BRepPrimAPI import BRepPrimAPI_MakeBox
    from OCP.gp import gp_Pnt
    return BRepAlgoAPI_Cut(s, BRepPrimAPI_MakeBox(gp_Pnt(*(np.asarray(lo) - 50)), gp_Pnt(hi[0] + 50, hi[1] + 50, suelo)).Shape()).Shape()
