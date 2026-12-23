"""Pruebas de la capa de ingeniería: del texto o los datos de un croquis a la pieza. Sin dependencias nuevas:

    cd motor && python -m unittest discover -s pruebas -v
"""
import json
import math
import os
import shutil
import stat
import sys
import tempfile
import unittest
from unittest import mock

import numpy as np

sys.path.insert(0, os.path.dirname(os.path.dirname(os.path.abspath(__file__))))

from everest_engine import brep  # noqa: E402
from everest_engine.ingenieria import bucle, comprobar, encargo, fabricacion, fisica, reglas, rhino, servicio, trazado, union  # noqa: E402
from everest_engine.ingenieria import manifold as mf  # noqa: E402

AGUA = "Manifold impreso en aluminio para agua, 25 L/min a 12 bar. Espacio 200 x 90 x 80 mm. Entrada G1/2 por la izquierda. 4 salidas G1/4 arriba cada 45 mm. 4 tornillos M5."
CNC = {"proceso": "cnc", "material": "al6082", "fluido": "aceite", "caudal_l_min": 30, "presion_bar": 160, "espacio": [160, 60, 60],
       "entrada": {"cara": "izquierda", "rosca": "G1/2"}, "salidas": {"cara": "arriba", "n": 3, "rosca": "G1/4", "paso": 40}, "anclajes": {"n": 4, "tornillo": "M6"}}


class Reglas(unittest.TestCase):
    def test_toda_regla_dice_de_donde_sale(self):
        fichas = reglas.catalogo()
        self.assertGreaterEqual(len(fichas), 15)
        for r in fichas:
            self.assertIn(r["tipo"], ("dimensiona", "forma", "limita", "comprueba"), r["id"])
            self.assertTrue(r["fuente"] and r["formula"] and r["titulo"], r["id"])

    def test_espesor_por_presion_es_lame(self):
        # con t = regla, la tensión de von Mises de Lamé en la cara interior es la admisible
        p, r, adm = 21.0, 6.0, 145.0
        t = fisica.espesor_por_presion(p, r, adm, 1.0)
        self.assertAlmostEqual(math.sqrt(3) * p * (r + t) ** 2 / ((r + t) ** 2 - r * r), adm, places=6)

    def test_diametro_por_velocidad_y_vuelta(self):
        d = fisica.diametro_por_velocidad(25 / 60000, 5.0)
        self.assertAlmostEqual(fisica.velocidad(25 / 60000, d, 5.0), 5.0, places=9)

    def test_rozamiento_laminar_es_poiseuille(self):
        q, d, L, mu = 1e-6, 5.0, 1000.0, 1e-3
        self.assertAlmostEqual(fisica.perdida_rozamiento(q, d, L, 1000.0, mu, 0.0) / (128 * mu * q * (L / 1000) / (math.pi * (d / 1000) ** 4)), 1.0, delta=0.002)

    def test_fuera_de_rango_avisa(self):
        with reglas.Cuaderno() as c:
            fisica.relacion_areas(10.0, [9.0, 9.0], 1.0, donde="nudo de prueba")
            fisica.relacion_areas(10.0, [6.0, 6.0], 1.0)
        self.assertEqual(len(c.avisos), 1)
        self.assertIn("nudo de prueba", c.avisos[0])
        self.assertEqual([u["valida"] for u in c.usos], [False, True])

    def test_la_seccion_depende_de_la_inclinacion(self):
        self.assertEqual(fabricacion.seccion_canal(90, 12, 45, 8), "circulo")
        self.assertEqual(fabricacion.seccion_canal(0, 12, 45, 8), "gota")
        self.assertEqual(fabricacion.seccion_canal(0, 6, 45, 8), "circulo")

    def test_el_perfil_rechaza_lo_que_no_conoce(self):
        with self.assertRaises(ValueError):
            fabricacion.perfil("lpbf", "alsi10mg", {"potencia_laser": 300})
        self.assertEqual(fabricacion.perfil("lpbf", "alsi10mg", {"pared_min": 1.4})["fuentes"]["pared_min"], "Dado en el encargo")


class Encargo(unittest.TestCase):
    def lee(self, texto=None, datos=None):
        return servicio.leer({"texto": texto, "datos": datos})["encargo"]

    def test_texto_completo(self):
        e = self.lee(AGUA)
        self.assertEqual((e["proceso"], e["material"], e["caudal_l_min"], e["presion_bar"]), ("lpbf", "alsi10mg", 25.0, 12.0))
        self.assertEqual(e["espacio"]["max"], [200, 90, 80])
        self.assertEqual(len(e["salidas"]), 4)
        x = sorted(s["pos"][0] for s in e["salidas"])
        self.assertEqual([round(b - a, 6) for a, b in zip(x, x[1:])], [45.0] * 3)
        self.assertTrue(all(s["dir"] == [0, 0, 1] and s["rosca"] == "G1/4" for s in e["salidas"]))
        self.assertEqual((e["entrada"]["dir"], e["entrada"]["rosca"]), ([-1, 0, 0], "G1/2"))
        self.assertEqual({a["tornillo"] for a in e["anclajes"]}, {"M5"})

    def test_lo_que_falta_se_supone_a_la_vista(self):
        e = self.lee("Manifold impreso para agua con 3 salidas")
        self.assertTrue(any("Presión" in s or "presión" in s for s in e["supuestos"]))
        self.assertTrue(any("Espacio" in s for s in e["supuestos"]))

    def test_texto_y_croquis_dicen_lo_mismo(self):
        a = self.lee(AGUA)
        b = self.lee(datos={"proceso": "lpbf", "material": "alsi10mg", "fluido": "agua", "caudal_l_min": 25, "presion_bar": 12, "espacio": [200, 90, 80],
                            "entrada": {"cara": "izquierda", "rosca": "G1/2"}, "salidas": {"cara": "arriba", "n": 4, "rosca": "G1/4", "paso": 45}, "anclajes": {"n": 4, "tornillo": "M5"}})
        self.assertEqual({**a, "supuestos": 0}, {**b, "supuestos": 0})

    def test_completar_dos_veces_no_cambia_nada(self):
        e = self.lee(AGUA)
        self.assertEqual(encargo.completar(json.loads(json.dumps(e))), e)

    def test_el_croquis_manda_sobre_el_texto(self):
        self.assertEqual(self.lee(AGUA, {"caudal_l_min": 40})["caudal_l_min"], 40)

    def test_zona_prohibida(self):
        e = self.lee(AGUA, {"obstaculos": [{"x": 60, "y": 20, "d": 12}, {"min": [0, 0, 0], "max": [20, 20, 20]}]})
        self.assertEqual([o["tipo"] for o in e["obstaculos"]], ["cilindro", "caja"])
        for malo in ({"x": 60, "d": 12}, {"tipo": "esfera", "x": 1, "y": 1, "d": 3}, {"min": [0, 0, 0], "max": [0, 5, 5]}, {"x": 1, "y": 1, "d": 0}):
            with self.assertRaises(ValueError, msg=str(malo)):
                self.lee(AGUA, {"obstaculos": [malo]})

    def test_errores_que_entiende_una_persona(self):
        for datos, dice in (({"entrada": {"cara": "norte"}}, "Cara desconocida"), ({"espacio": [200, 90, 5]}, "demasiado pequeño"), ({"caudal_l_min": -3}, "positivo"),
                            ({"salidas": {"cara": "arriba", "n": 4, "rosca": "G1/4", "paso": 5}}, "")):
            with self.assertRaises(ValueError) as x:
                self.lee(AGUA, datos)
            self.assertIn(dice, str(x.exception))

    def test_fluidos_a_su_temperatura(self):
        p = encargo.propiedades("agua", 20.0, 1.0)[0]
        rho, mu = p["rho"], p["mu"]
        self.assertAlmostEqual(rho, 998.2, delta=1.0)
        self.assertAlmostEqual(mu, 1.002e-3, delta=2e-5)
        p = encargo.propiedades("aceite", 40.0, 1.0)[0]
        rho, mu = p["rho"], p["mu"]
        self.assertAlmostEqual(mu / rho * 1e6, 46.0, delta=0.5)          # ISO VG 46


class Bucle(unittest.TestCase):
    def test_una_malla_que_engana_no_decide(self):
        dis, enc = {"pr": mock.Mock(q=np.array([1.0, 1.0]))}, {"reparto_tol_pct": 5.0}

        def con(*partes):
            r = iter([{"reparto": [x, 1 - x], "salidas_l_min": [x * 10, 10 - x * 10], "h_mm": 0.5, "celdas": 1, "perdida_pa": 100.0, "converge": True} for x in partes])
            with mock.patch.object(comprobar, "cfd", side_effect=lambda *a, **k: next(r)) as f:
                return comprobar.caudales(dis, enc, "x"), f.call_count
        c, n = con(0.62)                                     # lejos de cumplir: una basta para corregir
        self.assertEqual((n, c["incertidumbre_reparto_pct"]), (1, None))
        c, n = con(0.51, 0.515)                              # dos que coinciden
        self.assertEqual(n, 2)
        self.assertAlmostEqual(c["incertidumbre_reparto_pct"], 0.5)
        c, n = con(0.565, 0.52, 0.525)                       # la primera se separa: decide la mediana de tres
        self.assertEqual(n, 3)
        self.assertAlmostEqual(c["reparto"][0], 0.525)
        self.assertAlmostEqual(c["salidas_l_min"][0], 5.25)

    def test_aprende_de_la_vuelta_anterior(self):
        """Con una «simulación» cuyas pérdidas dependen del diámetro (y el modelo no lo sabe), el reparto converge en pocas vueltas."""
        enc = servicio.leer({"texto": AGUA})["encargo"]
        perfil = fabricacion.perfil(enc["proceso"], enc["material"], enc["maquina"])
        _, pr, bocas, _ = mf.preparar(enc, perfil, mf.orientar(enc, perfil)[0]["R"], None)
        sol = trazado.resolver(pr, 1, True)[0]
        red, n = sol["red"], len(sol["d"])
        hojas = [red.camino(i)[-1] for i in range(len(bocas) - 1)]
        z0, b, d0 = np.zeros(n), np.zeros(n), np.array(sol["d"], float)
        z0[hojas], b[hojas] = [-0.7, -0.7, 1.0, 1.3], -6.0
        obj, ve = pr.q / pr.q.sum(), pr.q.sum() / (math.pi * (bocas[0]["d_taladro"] / 2000) ** 2)

        def vueltas(aprende):
            d, z, previo, fallos = d0.copy(), np.zeros(n), None, []
            for _ in range(5):
                E = pr.ejes(red, sol["N"], d)
                x, p = trazado.reparto(pr, red, E, d, z0 + b * np.log(d / d0))
                fallos.append(float(np.abs(x / obj - 1).max()))
                dis = {"pr": pr, "sol": {**sol, "d": d}, "pieza": {"E": E}, "bocas": bocas}
                medido = bucle._calibra(dis, {"regimen": "laminar", "salidas_l_min": x * enc["caudal_l_min"], "perdida_pa": p - pr.rho * ve ** 2 / 2}, z)
                nuevo, z = bucle._reequilibra(dis, medido, previo if aprende else None)
                previo, d = (d, medido), nuevo
            return fallos
        con, sin = vueltas(True), vueltas(False)
        self.assertGreater(con[0], 0.15)
        self.assertLess(con[2], 0.03, con)
        self.assertLess(con[2], sin[2])

    def test_las_brocas_no_se_alejan_de_lo_medido(self):
        """Medida real del CFD con brocas de 15, 6, 6 y 6,8 mm: sin freno se iba a una de 11 mm, donde esa medida ya no dice nada."""
        enc = servicio.leer({"datos": CNC})["encargo"]
        dis = bucle.disenar(enc)
        d = np.asarray(dis["sol"]["d"], float)
        self.assertEqual(d.tolist(), [15.0, 6.0, 15.0, 6.0, 6.8])
        c = {"regimen": "turbulento", "salidas_l_min": np.array([0.902, 0.919, 1.179]) * 10, "perdida_pa": 33844.0, "sesgo_rozamiento": -0.02}
        nuevo, z = bucle._reequilibra(dis, bucle._calibra(dis, c, np.zeros(len(d))), None)
        self.assertLess(np.abs(np.log(nuevo / d)).max(), 0.25, nuevo)
        x, _ = trazado.reparto(dis["pr"], dis["sol"]["red"], dis["pieza"]["E"], nuevo, z)
        self.assertLess(np.abs(x * 3 - 1).max(), 0.05)

    def test_la_perdida_que_se_compara_es_la_que_se_informa(self):
        """El CFD da la presión estática; el límite del encargo es sobre la total, con la velocidad de entrada."""
        enc = servicio.leer({"datos": {**CNC, "perdida_max_bar": 0.34}})["encargo"]
        c = {"regimen": "laminar", "salidas_l_min": [10.0] * 3, "reparto": [1 / 3] * 3, "perdida_pa": 33900.0, "converge": True, "h_mm": 0.6}
        with tempfile.TemporaryDirectory() as t, mock.patch.object(comprobar, "caudales", return_value=c):
            r = bucle.optimizar(enc, t, vueltas=1, con_fea=False)
        h = r["historial"][0]
        self.assertGreater(h["perdida_corregida_pa"], 34000)
        self.assertFalse(h["perdida_cumple"])
        self.assertFalse(r["cumple"])


class Respaldo(unittest.TestCase):
    """Si un nudo no se deja unir, se repite con otro parche y, si era de Rhino, lo acaba haciendo EVEREST."""
    def prueba(self, nudos, *malos):
        cu, pedidos = reglas.Cuaderno(), []

        def hacer(con, finura):
            pedidos.append((con, finura))
            if len(pedidos) in malos:
                raise union.SinSolido(f"fallo {len(pedidos)}")
            return "pieza"
        return mf._construir_seguro(cu, nudos, hacer), pedidos, cu.avisos

    def test_otro_parche(self):
        self.assertEqual(self.prueba("rhino", 1), ("pieza", [("rhino", 1.0), ("rhino", 0.87)], []))

    def test_acaba_everest_y_lo_dice(self):
        _, pedidos, avisos = self.prueba("rhino", 1, 2)
        self.assertEqual(pedidos[-1], (None, 1.0))
        self.assertIn("los ha hecho EVEREST", avisos[0])

    def test_si_nada_vale_se_cuenta_el_primer_fallo(self):
        with self.assertRaisesRegex(ValueError, "fallo 1"):
            self.prueba(None, 1, 2, 3)


class Pieza(unittest.TestCase):
    """Genera de verdad, sin simular (unos segundos la mecanizada; medio minuto la impresa)."""
    def setUp(self):
        self.c = tempfile.mkdtemp(prefix="everest-prueba-")

    def tearDown(self):
        shutil.rmtree(self.c, ignore_errors=True)

    def genera(self, datos=None, texto=None):
        e = servicio.leer({"texto": texto, "datos": datos})["encargo"]
        return e, servicio.generar({"encargo": e, "carpeta": self.c, "simular": False})

    def revisa(self, e, r):
        f = r["ficha"]
        self.assertTrue(f["valido"])
        self.assertEqual(f["solidos"], 1)
        s = brep.import_step(os.path.join(self.c, r["ficheros"]["step"]))
        self.assertEqual(r["step"]["solidos"], 1)
        self.assertLess(abs(r["step"]["error_volumen_pct"]), 0.05)
        self.assertGreater(len(brep.faces(s)), 0)
        for i in range(3):                                               # dentro del espacio pedido
            self.assertGreaterEqual(f["min"][i], e["espacio"]["min"][i] - 0.01)
            self.assertLessEqual(f["max"][i], e["espacio"]["max"][i] + 0.01)

    def test_mecanizada_es_toda_exacta(self):
        e, r = self.genera(CNC)
        self.revisa(e, r)
        self.assertEqual(r["ficha"]["caras_nurbs"], 0)
        self.assertEqual(self.genera(CNC)[1]["ficha"]["volumen_mm3"], r["ficha"]["volumen_mm3"])

    def test_impresa_une_exacto_y_organico(self):
        e, r = self.genera(texto=AGUA)
        self.revisa(e, r)
        self.assertGreater(r["ficha"]["caras_exactas"], 20)
        self.assertGreater(r["ficha"]["caras_nurbs"], 20)
        self.assertGreater(r["ficha"]["area_exacta_pct"], 80)
        self.assertLess(max(n["desviacion_max_mm"] for n in r["nudos"]), 0.3)
        self.assertGreaterEqual(r["impresion"]["pared_min_real_mm"], 0.85 * r["impresion"]["pared_min_pedida_mm"])


FALSO = '''#!%s
# Un Rhino de mentira: habla el mismo idioma que puente_rhino.py.
import json, os, re, socket, sys
s = open(sys.argv[1], encoding="utf-8").read()
carpeta, testigo = re.search(r'CARPETA = r"(.*)"', s)[1], re.search(r'TESTIGO = "(.*)"', s)[1]
srv = socket.create_server(("127.0.0.1", 0))
open(os.path.join(carpeta, "t"), "w").write(json.dumps({"puerto": srv.getsockname()[1], "proceso": os.getpid()}))
os.rename(os.path.join(carpeta, "t"), os.path.join(carpeta, "listo.json"))
c = srv.accept()[0]; f = c.makefile("rw", encoding="utf-8", newline="\\n")
for l in f:
    q = json.loads(l)
    if q["testigo"] != testigo: r = {"ok": False, "error": "Testigo incorrecto"}
    elif q["orden"] == "ping": r = {"ok": True, "resultado": {"version": "8", "pid": os.getpid()}}
    elif q["orden"] == "gh": r = {"ok": True, "resultado": {"salidas": {"Tensión": {"numero": 3.5}}, "errores": q["datos"]["entradas"].get("mal", []), "avisos": []}}
    elif q["orden"] == "muere": os._exit(1)
    else: r = {"ok": False, "error": "No existe «%%s»" %% q["orden"]}
    f.write(json.dumps(r) + "\\n"); f.flush()
    if q["orden"] == "fin": break
'''


@unittest.skipIf(os.name == "nt", "usa un ejecutable de mentira")
class Puente(unittest.TestCase):
    def setUp(self):
        self.c = tempfile.mkdtemp(prefix="everest-prueba-")
        self.exe = os.path.join(self.c, "rhino")
        with open(self.exe, "w", encoding="utf-8") as f:
            f.write(FALSO % sys.executable)
        os.chmod(self.exe, os.stat(self.exe).st_mode | stat.S_IXUSR)
        self.m = mock.patch.dict(os.environ, {"EVEREST_RHINO": self.exe})
        self.m.start()
        rhino._puente = None

    def tearDown(self):
        if rhino._puente is not None:
            rhino._puente.cierra()
            rhino._puente = None
        self.m.stop()
        shutil.rmtree(self.c, ignore_errors=True)

    def test_va_y_vuelve_con_acentos(self):
        r = servicio.grasshopper({"archivo": "x.gh", "entradas": {"Potencia": 5}, "salidas": ["Tensión"], "carpeta": self.c})
        self.assertEqual(r["salidas"]["Tensión"]["numero"], 3.5)

    def test_los_errores_de_grasshopper_llegan(self):
        with self.assertRaisesRegex(ValueError, "Grasshopper: Loft: sin curvas"):
            servicio.grasshopper({"archivo": "x.gh", "entradas": {"mal": ["Loft: sin curvas"]}, "salidas": [], "carpeta": self.c})
        with self.assertRaisesRegex(ValueError, "No existe"):
            rhino.pide("inventada")

    def test_si_se_cierra_se_repone(self):
        pid = rhino.pide("ping")["pid"]
        with self.assertRaises(ConnectionError):
            rhino.pide("muere")
        self.assertNotEqual(rhino.pide("ping")["pid"], pid)

    def test_sin_rhino_lo_dice(self):
        with mock.patch.dict(os.environ, {"EVEREST_RHINO": "no"}):
            self.assertIsNone(rhino.ejecutable())
            with self.assertRaisesRegex(ValueError, "no está instalado"):
                rhino.pide("ping")


if __name__ == "__main__":
    unittest.main()
