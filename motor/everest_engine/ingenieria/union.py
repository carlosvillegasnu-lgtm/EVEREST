"""Unión de lo exacto y lo orgánico en un solo sólido B-rep, sin perder qué es cada cara, y salida a STEP con nombres."""
import numpy as np
from OCP.BRepAlgoAPI import BRepAlgoAPI_Cut, BRepAlgoAPI_Fuse
from OCP.BRepBuilderAPI import BRepBuilderAPI_Copy
from OCP.BRepAdaptor import BRepAdaptor_Surface
from OCP.BRep import BRep_Tool
from OCP.BRepMesh import BRepMesh_IncrementalMesh
from OCP.gp import gp_Pnt, gp_Vec
from OCP.TopLoc import TopLoc_Location
from OCP.BRepCheck import BRepCheck_Analyzer
from OCP.BRepGProp import BRepGProp
from OCP.collections import List_TopoDS_Shape
from OCP.GeomAbs import GeomAbs_BezierSurface, GeomAbs_BSplineSurface
from OCP.GProp import GProp_GProps
from OCP.ShapeUpgrade import ShapeUpgrade_UnifySameDomain
from OCP.TopAbs import TopAbs_REVERSED, TopAbs_SOLID
from OCP.TopoDS import TopoDS

from .. import brep


def _calla():
    """OpenCascade escribe avisos por la salida estándar, que aquí es el canal del protocolo."""
    from OCP.Message import Message
    m = Message.DefaultMessenger_s()
    for x in list(m.Printers()):
        m.RemovePrinter(x)


_calla()


class SinSolido(ValueError):
    """La geometría no ha dado un sólido válido. No es culpa del encargo: con otra malla en los nudos suele salir."""


class Pieza:
    """Forma B-rep cuyas caras saben de dónde vienen: {huella de la cara: nombre}."""
    def __init__(self, forma, nombres):
        self.forma = forma
        self.nombres = {hash(f): nombres for f in brep.faces(forma)} if isinstance(nombres, str) else dict(nombres)

    def nombre(self, cara):
        return self.nombres.get(hash(cara), "")


def _op(cls, a, b, fuzzy):
    o = cls()
    A, B = List_TopoDS_Shape(), List_TopoDS_Shape()
    for x in a:
        A.Append(x.forma)
    for x in b:
        B.Append(x.forma)
    o.SetArguments(A)
    o.SetTools(B)
    o.SetRunParallel(True)
    if fuzzy:
        o.SetFuzzyValue(fuzzy)
    o.Build()
    if not o.IsDone():
        return None
    nombres = {}
    for x in list(a) + list(b):
        for f in brep.faces(x.forma):
            n = x.nombre(f)
            hijas = list(o.Modified(f))
            for h in hijas:
                nombres.setdefault(hash(h), n)
            if not hijas and not o.IsDeleted(f):
                nombres.setdefault(hash(f), n)
    return Pieza(o.Shape(), nombres)


def solidos(forma):
    return [TopoDS.Solid(s) for s in brep._unique(forma, TopAbs_SOLID)]


def volumen(forma):
    p = GProp_GProps()
    BRepGProp.VolumeProperties_s(forma, p)
    return p.Mass()


def valida(forma):
    return BRepCheck_Analyzer(forma).IsValid()


def _prueba(cls, a, b, que):
    """La booleana con tolerancias crecientes hasta dar un sólido válido."""
    fallo = ""
    for fz in (0.0, 1e-4, 1e-3, 5e-3):
        r = _op(cls, a, b, fz)
        if r is None:
            fallo = "la operación no terminó"
            continue
        if not solidos(r.forma):
            fallo = "no queda ningún sólido"
            continue
        if not valida(r.forma):
            fallo = "el resultado no es válido"
            continue
        return r
    raise SinSolido(f"No se pudo {que}: {fallo}")


def fundir(piezas, que="unir las piezas"):
    return piezas[0] if len(piezas) == 1 else _prueba(BRepAlgoAPI_Fuse, piezas[:1], piezas[1:], que)


def restar(a, bs, que="vaciar los canales"):
    return _prueba(BRepAlgoAPI_Cut, [a], bs, que) if bs else a


def copia(p):
    """Copia independiente: las operaciones de limpieza retocan tolerancias de aristas compartidas con otras piezas."""
    c = BRepBuilderAPI_Copy(p.forma)
    return Pieza(c.Shape(), {hash(c.ModifiedShape(f)): p.nombre(f) for f in brep.faces(p.forma)})


def unificar(p):
    """Junta las caras contiguas que son la misma superficie (planos, cilindros, conos): menos caras, mismo sólido."""
    original, p = p, copia(p)
    u = ShapeUpgrade_UnifySameDomain(p.forma, True, True, False)
    u.SetLinearTolerance(1e-4)
    u.SetAngularTolerance(1e-4)
    u.Build()
    h = u.History()
    nombres = {}
    for f in brep.faces(p.forma):
        n = p.nombre(f)
        hijas = list(h.Modified(f))
        for x in hijas:
            nombres.setdefault(hash(x), n)
        if not hijas and not h.IsRemoved(f):
            nombres.setdefault(hash(f), n)
    r = Pieza(u.Shape(), nombres)
    return r if valida(r.forma) and abs(volumen(r.forma) / volumen(original.forma) - 1) < 1e-6 else original


def caja(forma, tol=0.05):
    """Caja de la superficie de verdad: la rápida de OpenCascade rodea los polos de las NURBS y se pasa milímetros."""
    BRepMesh_IncrementalMesh(forma, tol, False, 0.3, True)
    x = []
    for f in brep.faces(forma):
        loc = TopLoc_Location()
        t = BRep_Tool.Triangulation_s(f, loc)
        if t is not None:
            m = loc.Transformation()
            x += [(q.X(), q.Y(), q.Z()) for q in (t.Node(k).Transformed(m) for k in range(1, t.NbNodes() + 1))]
    x = np.array(x)
    return x.min(0), x.max(0)


def ficha(p):
    """Qué hay en el sólido: caras exactas y orgánicas, volumen y validez."""
    ex = org = 0
    a_ex = a_org = 0.0
    for f in brep.faces(p.forma):
        g = GProp_GProps()
        BRepGProp.SurfaceProperties_s(f, g)
        if BRepAdaptor_Surface(f).GetType() in (GeomAbs_BSplineSurface, GeomAbs_BezierSurface):
            org += 1
            a_org += g.Mass()
        else:
            ex += 1
            a_ex += g.Mass()
    i = brep.info(p.forma)
    return {"caras_exactas": ex, "caras_nurbs": org, "area_exacta_pct": 100 * a_ex / (a_ex + a_org), "solidos": i["solids"],
            "volumen_mm3": i["volume_mm3"], "min": i["min"], "max": i["max"], "valido": valida(p.forma)}


def teselar(p, tol=0.05, ang=0.25):
    """Triángulos con la normal exacta de la superficie. Devuelve posiciones (n,3,3), normales, número de cara y nombres."""
    BRepMesh_IncrementalMesh(p.forma, tol, False, ang, True)
    T, N, I, nombres = [], [], [], []
    for i, f in enumerate(brep.faces(p.forma)):
        nombres.append(p.nombre(f))
        loc = TopLoc_Location()
        t = BRep_Tool.Triangulation_s(f, loc)
        if t is None:
            continue
        m = loc.Transformation()
        x = np.array([[q.X(), q.Y(), q.Z()] for q in (t.Node(k).Transformed(m) for k in range(1, t.NbNodes() + 1))])
        s, q, du, dv = BRepAdaptor_Surface(f, False), gp_Pnt(), gp_Vec(), gp_Vec()
        n = np.zeros_like(x)
        for k in range(len(x)):
            uv = t.UVNode(k + 1)
            s.D1(uv.X(), uv.Y(), q, du, dv)
            w = du.Crossed(dv)
            n[k] = (w.X(), w.Y(), w.Z())
        tr = np.array([t.Triangle(k).Get() for k in range(1, t.NbTriangles() + 1)]) - 1
        if f.Orientation() == TopAbs_REVERSED:
            tr, n = tr[:, [0, 2, 1]], -n
        l = np.linalg.norm(n, axis=1)
        X = x[tr]
        g = np.cross(X[:, 1] - X[:, 0], X[:, 2] - X[:, 0])
        g /= np.maximum(np.linalg.norm(g, axis=1), 1e-12)[:, None]
        M = np.where((l > 1e-9)[tr][..., None], (n / np.maximum(l, 1e-12)[:, None])[tr], g[:, None, :])
        T.append(X); N.append(M); I.append(np.full(len(tr), i))
    return np.concatenate(T), np.concatenate(N), np.concatenate(I), nombres


# ---------------------------------------------------------------- STEP con nombres y colores

COLORES = {"Canal": (0.20, 0.45, 0.85), "Rosca": (0.85, 0.35, 0.15), "Cara": (0.85, 0.55, 0.15), "Taladro": (0.85, 0.55, 0.15),
           "Base": (0.55, 0.55, 0.58), "Nudo": (0.35, 0.62, 0.55), "Exterior": (0.72, 0.74, 0.78)}


def a_step(p, ruta, nombre):
    """Escribe un STEP AP242 con un único producto; cada cara lleva su nombre y un color por tipo."""
    from OCP.IFSelect import IFSelect_RetDone
    from OCP.Interface import Interface_Static
    from OCP.Quantity import Quantity_Color, Quantity_TOC_RGB
    from OCP.STEPCAFControl import STEPCAFControl_Writer
    from OCP.STEPControl import STEPControl_AsIs
    from OCP.TCollection import TCollection_ExtendedString
    from OCP.TDataStd import TDataStd_Name
    from OCP.TDocStd import TDocStd_Document
    from OCP.XCAFDoc import XCAFDoc_ColorSurf, XCAFDoc_DocumentTool
    s = solidos(p.forma)
    forma = s[0] if len(s) == 1 else p.forma
    doc = TDocStd_Document(TCollection_ExtendedString("BinXCAF"))
    ft, ct = XCAFDoc_DocumentTool.ShapeTool_s(doc.Main()), XCAFDoc_DocumentTool.ColorTool_s(doc.Main())
    raiz = ft.AddShape(forma, False)
    TDataStd_Name.Set_s(raiz, TCollection_ExtendedString(nombre, True))
    for f in brep.faces(forma):
        n = p.nombre(f)
        if not n:
            continue
        e = ft.AddSubShape(raiz, f)
        if e.IsNull():
            continue
        TDataStd_Name.Set_s(e, TCollection_ExtendedString(n, True))
        c = COLORES.get(n.split(" ")[0])
        if c:
            ct.SetColor(e, Quantity_Color(*c, Quantity_TOC_RGB), XCAFDoc_ColorSurf)
    w = STEPCAFControl_Writer()
    Interface_Static.SetCVal_s("write.step.schema", "AP242DIS")
    Interface_Static.SetIVal_s("write.stepcaf.subshapes.name", 1)
    Interface_Static.SetCVal_s("write.step.product.name", nombre)
    w.SetNameMode(True)
    w.SetColorMode(True)
    if not w.Transfer(doc, STEPControl_AsIs) or w.Write(ruta) != IFSelect_RetDone:
        raise ValueError("No se pudo escribir el STEP")
    return ruta


def relee(ruta, vol):
    """Vuelve a leer el STEP y comprueba que es un solo sólido válido con el mismo volumen."""
    f = brep.import_step(ruta)
    n, v = len(solidos(f)), volumen(f)
    return {"solidos": n, "valido": valida(f), "volumen_mm3": v, "error_volumen_pct": 100 * abs(v / vol - 1), "caras": len(brep.faces(f))}
