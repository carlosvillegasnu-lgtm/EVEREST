# -*- coding: utf-8 -*-
# Se ejecuta DENTRO de Rhino (IronPython 2.7, Rhino 7 u 8), en una ventana propia que arranca EVEREST y que nadie toca.
# Escucha en 127.0.0.1 una orden JSON por línea y responde otra: el mismo trato que el motor de EVEREST.
# Solo admite las órdenes de abajo; no ejecuta código que le manden.
import clr
clr.AddReference("System")
clr.AddReference("RhinoCommon")
import json
import os
import time
import traceback

import System
import Rhino
import Rhino.Geometry as rg
from System.Net import IPAddress
from System.Net.Sockets import TcpListener
from System.Threading import ManualResetEvent, Thread, ThreadStart

CARPETA = r"@CARPETA@"
TESTIGO = "@TESTIGO@"
PADRE = int("@PADRE@")
ESPERA_MIN = float("@ESPERA@")          # se cierra sola si nadie la usa


class Estado(object):
    ultimo = time.time()
    fin = False


# ---------------------------------------------------------------- utilidades

def a_json(o):
    """json.dumps de IronPython se atraganta con los acentos que vienen de .NET."""
    if o is None:
        return "null"
    if isinstance(o, bool):
        return "true" if o else "false"
    if isinstance(o, (int, long)):
        return "%d" % o
    if isinstance(o, float):
        return repr(o) if o == o and abs(o) != float("inf") else "null"
    if isinstance(o, dict):
        return "{" + ",".join(a_json("%s" % k) + ":" + a_json(v) for k, v in o.items()) + "}"
    if isinstance(o, (list, tuple)):
        return "[" + ",".join(a_json(v) for v in o) + "]"
    t = "%s" % o
    return '"' + "".join(c if 32 <= ord(c) < 127 and c not in '"\\' else "\\u%04x" % ord(c) for c in t) + '"'


def en_principal(f):
    """RhinoCommon y Grasshopper se usan desde el hilo principal de Rhino."""
    r = {}
    listo = ManualResetEvent(False)

    def g():
        try:
            r["v"] = f()
        except Exception as e:
            r["e"] = "%s" % e
            r["t"] = traceback.format_exc()
            anota(r["t"])
        finally:
            listo.Set()
    Rhino.RhinoApp.InvokeOnUiThread(System.Action(g))
    listo.WaitOne()
    if "e" in r:
        raise ValueError(r["e"] or r["t"])
    return r["v"]


def lee_malla(ruta):
    """EVM1: nº de vértices, nº de triángulos, xyz en float32 e índices en uint32."""
    f = System.IO.BinaryReader(System.IO.File.OpenRead(ruta))
    try:
        if "".join(chr(b) for b in f.ReadBytes(4)) != "EVM1":
            raise ValueError("Malla no valida")
        nv, nt = int(f.ReadUInt32()), int(f.ReadUInt32())
        m = rg.Mesh()
        m.Vertices.UseDoublePrecisionVertices = True
        for _ in range(nv):
            m.Vertices.Add(rg.Point3d(f.ReadSingle(), f.ReadSingle(), f.ReadSingle()))
        for _ in range(nt):
            m.Faces.AddFace(int(f.ReadUInt32()), int(f.ReadUInt32()), int(f.ReadUInt32()))
    finally:
        f.Close()
    m.Normals.ComputeNormals()
    m.Compact()
    return m


def escribe_step(breps, ruta):
    doc = Rhino.RhinoDoc.CreateHeadless(None)
    try:
        doc.ModelUnitSystem = Rhino.UnitSystem.Millimeters
        doc.ModelAbsoluteTolerance = 0.001
        for i, (b, nombre) in enumerate(breps):
            a = Rhino.DocObjects.ObjectAttributes()
            a.Name = nombre
            doc.Objects.AddBrep(b, a)
        o = Rhino.FileIO.FileStpWriteOptions()
        o.SplitClosedSurfaces = False
        if not Rhino.FileIO.FileStp.Write(ruta, doc, o):
            raise ValueError("Rhino no pudo escribir " + ruta)
    finally:
        doc.Dispose()


def lee_brep(ruta):
    """El primer sólido de un STEP o 3DM."""
    doc = Rhino.RhinoDoc.CreateHeadless(None)
    try:
        doc.ModelUnitSystem = Rhino.UnitSystem.Millimeters
        ok = Rhino.FileIO.FileStp.Read(ruta, doc, Rhino.FileIO.FileStpReadOptions()) if ruta.lower().endswith((".stp", ".step")) else doc.Import(ruta)
        if not ok:
            raise ValueError("Rhino no pudo leer " + ruta)
        out = []
        for x in doc.Objects:
            g = x.Geometry
            if isinstance(g, rg.Extrusion):
                g = g.ToBrep()
            out.append(g.Duplicate())
        return out
    finally:
        doc.Dispose()


# ---------------------------------------------------------------- órdenes

def orden_ping(a):
    v = Rhino.RhinoApp.Version
    return {"rhino": "%d.%d.%d" % (v.Major, v.Minor, v.Build), "carpeta": CARPETA, "proceso": System.Diagnostics.Process.GetCurrentProcess().Id,
            "licencia": "%s" % Rhino.RhinoApp.InstallationType}


def orden_nudos(a):
    """Malla del campo implícito -> cuádruplos alineados con la curvatura (QuadRemesh) -> SubD que pasa por los vértices -> NURBS."""
    fichas = []
    for n in a["nudos"]:
        t0 = time.time()
        m = lee_malla(n["malla"])
        p = rg.QuadRemeshParameters()
        p.TargetEdgeLength = n["lado"]
        p.AdaptiveQuadCount = True
        p.AdaptiveSize = n.get("adaptativo", 30.0)
        p.DetectHardEdges = False
        p.PreserveMeshArrayEdgesMode = 0
        q = m.QuadRemesh(p)
        if q is None or q.Faces.Count == 0:
            raise ValueError("QuadRemesh no ha dado resultado")
        t1 = time.time()
        # los vértices de la malla de cuádruplos se llevan al campo (malla fina) y la superficie límite pasa por ellos
        pts = [rg.Point3d(q.Vertices[i]) for i in range(q.Vertices.Count)]
        pts = [m.ClosestPoint(x) for x in pts]
        for i, x in enumerate(pts):
            q.Vertices.SetVertex(i, x)
        s = rg.SubD.CreateFromMesh(q, rg.SubDCreationOptions.Smooth)
        if s is None:
            raise ValueError("No se pudo crear la SubD")
        inter = s.InterpolateSurfacePoints(System.Array[rg.Point3d](pts)) if s.Vertices.Count == len(pts) else False
        o = rg.SubDToBrepOptions(True, getattr(rg.SubDToBrepOptions.ExtraordinaryVertexProcessOption, n.get("extraordinarios", "LocalG1")))
        b = s.ToBrep(o)
        if b is None or not b.IsSolid:
            raise ValueError("La SubD no ha dado un solido cerrado")
        if b.SolidOrientation == rg.BrepSolidOrientation.Inward:
            b.Flip()
        escribe_step([(b, n.get("nombre", "nudo"))], n["salida"])
        trian = sum(1 for i in range(q.Faces.Count) if q.Faces[i].IsTriangle)
        fichas.append({"cuadros": q.Faces.Count, "triangulos": trian, "caras": b.Faces.Count, "interpola": bool(inter), "valido": bool(b.IsValid),
                       "remallar_s": round(t1 - t0, 2), "total_s": round(time.time() - t0, 2)})
    return {"nudos": fichas}


def _grasshopper():
    gh = Rhino.RhinoApp.GetPlugInObject("Grasshopper")
    if gh is None:
        raise ValueError("Grasshopper no esta disponible")
    if not gh.IsEditorLoaded():
        gh.LoadEditor()
        gh.HideEditor()
    clr.AddReference("Grasshopper")
    clr.AddReference("GH_IO")
    import Grasshopper
    return Grasshopper


def _abre(GH, ruta):
    io = GH.Kernel.GH_DocumentIO()
    if not io.Open(ruta):
        raise ValueError("Grasshopper no pudo abrir " + ruta)
    d = io.Document
    d.Enabled = True
    return d


def _params(GH, d):
    """Entradas y salidas de la definición. Entradas: deslizadores, interruptores, listas y paneles o parámetros sueltos sin nada
    conectado. Salidas: por apodo, o dentro de un grupo «RH_OUT:nombre» como en Hops."""
    ent, sal, grupos = {}, {}, {}
    for o in d.Objects:
        if isinstance(o, GH.Kernel.Special.GH_Group) and o.NickName and o.NickName.upper().startswith(("RH_IN:", "RH_OUT:")):
            t, n = o.NickName.split(":", 1)
            for i in o.ObjectIDs:
                grupos[i] = (t.upper(), n)
    for o in d.Objects:
        g = grupos.get(o.InstanceGuid)
        if isinstance(o, GH.Kernel.Special.GH_ColourSwatch):
            continue
        if isinstance(o, GH.Kernel.IGH_Param):
            n = g[1] if g else o.NickName
            if o.SourceCount == 0 and not (g and g[0] == "RH_OUT"):
                ent.setdefault(n, o)
            elif g is None or g[0] == "RH_OUT":
                sal.setdefault(n, o)
        elif isinstance(o, GH.Kernel.IGH_Component):
            for p in o.Params.Output:
                sal.setdefault(p.NickName, p)
                sal.setdefault("%s.%s" % (o.NickName, p.NickName), p)
    return ent, sal


def _tipo(GH, o):
    S = GH.Kernel.Special
    if isinstance(o, S.GH_NumberSlider):
        s = o.Slider
        return {"tipo": "numero", "valor": float(str(s.Value)), "min": float(str(s.Minimum)), "max": float(str(s.Maximum)), "decimales": s.DecimalPlaces, "entero": "%s" % s.Type != "Float"}
    if isinstance(o, S.GH_BooleanToggle):
        return {"tipo": "si_no", "valor": bool(o.Value)}
    if isinstance(o, S.GH_ValueList):
        return {"tipo": "lista", "valor": o.FirstSelectedItem.Name if o.FirstSelectedItem else None, "opciones": [i.Name for i in o.ListItems]}
    if isinstance(o, S.GH_Panel):
        return {"tipo": "texto", "valor": o.UserText}
    return {"tipo": o.TypeName}


def _pon(GH, o, v):
    S = GH.Kernel.Special
    if isinstance(o, S.GH_NumberSlider):
        x = System.Decimal(float(v))
        if x < o.Slider.Minimum or x > o.Slider.Maximum:
            raise ValueError("«%s» = %s se sale del deslizador (%s a %s)" % (o.NickName, v, o.Slider.Minimum, o.Slider.Maximum))
        o.SetSliderValue(x)
    elif isinstance(o, S.GH_BooleanToggle):
        o.Value = bool(v)
    elif isinstance(o, S.GH_ValueList):
        k = [i for i in range(o.ListItems.Count) if o.ListItems[i].Name == v]
        if not k:
            raise ValueError("«%s» no tiene la opcion %s" % (o.NickName, v))
        o.SelectItem(k[0])
    elif isinstance(o, S.GH_Panel):
        o.UserText = "%s" % v
    else:
        vs = v if isinstance(v, list) else [v]
        o.PersistentData.Clear()
        for x in vs:
            if isinstance(x, dict) and "archivo" in x:
                for g in lee_brep(x["archivo"]):
                    o.PersistentData.Append(GH.Kernel.GH_Convert.ToGoo(g), GH.Kernel.Data.GH_Path(0))
            else:
                p = clr.GetClrType(type(o)).GetMethod("SetPersistentData", System.Array[System.Type]([System.Array[System.Object]]))
                p.Invoke(o, System.Array[System.Object]([System.Array[System.Object]([x])]))
                break
    o.ExpireSolution(False)


def _recoge(GH, p, nombre, carpeta):
    num, tex, geo, malla = [], [], [], []
    for rama in p.VolatileData.Paths:
        for g in p.VolatileData.get_Branch(rama):
            if g is None:
                continue
            v = g.ScriptVariable()
            if isinstance(v, (rg.Surface, rg.Extrusion)):
                v = v.ToBrep()
            if isinstance(v, rg.SubD):
                v = v.ToBrep()
            if isinstance(v, rg.Brep):
                geo.append(v)
            elif isinstance(v, rg.Mesh):
                malla.append(v)
            elif isinstance(v, bool):
                tex.append("si" if v else "no")
            elif isinstance(v, (int, float)):
                num.append(float(v))
            elif isinstance(v, (str, unicode)):
                tex.append(v)
            else:
                tex.append("%s" % v)
    r = {"numeros": num[:2000], "textos": tex[:500], "solidos": len(geo), "cerrados": sum(1 for b in geo if b.IsSolid), "mallas": len(malla)}
    limpio = "".join(c if c.isalnum() or c in "-_" else "_" for c in nombre)
    if geo:
        r["step"] = os.path.join(carpeta, limpio + ".stp")
        escribe_step([(b, "%s %d" % (nombre, i + 1)) for i, b in enumerate(geo)], r["step"])
    if malla:
        r["stl"] = os.path.join(carpeta, limpio + ".stl")
        m = rg.Mesh()
        for x in malla:
            m.Append(x)
        doc = Rhino.RhinoDoc.CreateHeadless(None)
        doc.Objects.AddMesh(m)
        Rhino.FileIO.FileStl.Write(r["stl"], doc, Rhino.FileIO.FileStlWriteOptions())
        doc.Dispose()
    return r


def orden_gh_leer(a):
    GH = _grasshopper()
    d = _abre(GH, a["archivo"])
    try:
        ent, sal = _params(GH, d)
        libs = {}
        for o in d.Objects:
            i = GH.Instances.ComponentServer.FindAssemblyByObject(o)
            if i is not None and not i.IsCoreLibrary:
                libs[i.Name] = "%s" % (i.Version or i.AssemblyVersion)
        return {"entradas": dict((k, _tipo(GH, o)) for k, o in ent.items()), "salidas": sorted(sal.keys()), "plugins": libs, "objetos": d.ObjectCount}
    finally:
        d.Dispose()


def orden_gh(a):
    """Recalcula una definición con otros valores. Sin IA y sin nadie delante."""
    GH = _grasshopper()
    t0 = time.time()
    d = _abre(GH, a["archivo"])
    try:
        ent, sal = _params(GH, d)
        for k, v in (a.get("entradas") or {}).items():
            if k not in ent:
                raise ValueError("La definicion no tiene la entrada «%s». Tiene: %s" % (k, ", ".join(sorted(x for x in ent if x))))
            _pon(GH, ent[k], v)
        d.NewSolution(True)
        malos, avisos = [], []
        N = GH.Kernel.GH_RuntimeMessageLevel
        for o in d.Objects:
            if isinstance(o, GH.Kernel.IGH_ActiveObject):
                malos += ["%s: %s" % (o.NickName, m) for m in o.RuntimeMessages(N.Error)]
                avisos += ["%s: %s" % (o.NickName, m) for m in o.RuntimeMessages(N.Warning)]
        out = {}
        for k in a["salidas"]:
            if k not in sal:
                raise ValueError("La definicion no tiene la salida «%s». Tiene: %s" % (k, ", ".join(sorted(sal))))
            sal[k].CollectData()
            out[k] = _recoge(GH, sal[k], k, a["carpeta"])
        return {"salidas": out, "errores": malos, "avisos": avisos[:50], "segundos": round(time.time() - t0, 2)}
    finally:
        d.Dispose()


def orden_fin(a):
    Estado.fin = True
    return {"adios": True}


ORDENES = {"ping": orden_ping, "nudos": orden_nudos, "gh.leer": orden_gh_leer, "gh": orden_gh, "fin": orden_fin}


# ---------------------------------------------------------------- servidor

def atiende(cliente):
    st = cliente.GetStream()
    e = System.Text.UTF8Encoding(False)
    r, w = System.IO.StreamReader(st, e), System.IO.StreamWriter(st, e)
    w.AutoFlush = True
    try:
        while not Estado.fin:
            linea = r.ReadLine()
            if linea is None:
                return
            Estado.ultimo = time.time()
            try:
                q = json.loads(linea)
                if q.get("testigo") != TESTIGO:
                    raise ValueError("Testigo incorrecto")
                f = ORDENES[q["orden"]]
                a = q.get("datos") or {}
                res = a_json({"ok": True, "resultado": en_principal(lambda: f(a))})
            except Exception as x:
                res = a_json({"ok": False, "error": "%s" % x or traceback.format_exc()})
            w.WriteLine(res)
            Estado.ultimo = time.time()
    finally:
        cliente.Close()


def anota(t):
    with open(os.path.join(CARPETA, "puente.log"), "a") as f:
        f.write(t + "\n")


def servidor():
    s = TcpListener(IPAddress.Loopback, 0)
    s.Start()
    d = {"puerto": s.LocalEndpoint.Port, "proceso": System.Diagnostics.Process.GetCurrentProcess().Id}
    tmp = os.path.join(CARPETA, "listo.tmp")
    with open(tmp, "w") as f:
        f.write(a_json(d))
    System.IO.File.Move(tmp, os.path.join(CARPETA, "listo.json"))
    try:
        while not Estado.fin:
            if s.Pending():
                try:
                    atiende(s.AcceptTcpClient())
                except Exception:                # un cliente que se corta no tira el puente
                    anota(traceback.format_exc())
                continue
            Thread.Sleep(100)
            if PADRE:
                try:
                    System.Diagnostics.Process.GetProcessById(PADRE)
                except Exception:
                    Estado.fin = True            # EVEREST se ha cerrado
            if time.time() - Estado.ultimo > ESPERA_MIN * 60:
                Estado.fin = True
    finally:
        s.Stop()

        def cierra():
            if Rhino.RhinoDoc.ActiveDoc is not None:
                Rhino.RhinoDoc.ActiveDoc.Modified = False
            Rhino.RhinoApp.Exit(False)
        Rhino.RhinoApp.InvokeOnUiThread(System.Action(cierra))


hilo = Thread(ThreadStart(servidor))
hilo.IsBackground = True
hilo.Start()
try:
    Rhino.UI.RhinoEtoApp.MainWindow.Minimize()
except Exception:
    pass
