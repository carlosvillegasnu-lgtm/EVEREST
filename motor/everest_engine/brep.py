"""Exact B-rep operations on OpenCascade shapes. Shapes live as .brep files; faces are numbered in the order of
TopExp's indexed map, which is the same numbering the tessellation carries, so a face picked in the viewer is the
face the operation receives."""
import os
import numpy as np

from OCP.BRep import BRep_Tool, BRep_Builder
from OCP.BRepAdaptor import BRepAdaptor_Surface
from OCP.BRepMesh import BRepMesh_IncrementalMesh
from OCP.BRepTools import BRepTools
from OCP.BRepGProp import BRepGProp
from OCP.GProp import GProp_GProps
from OCP.Bnd import Bnd_Box
from OCP.BRepBndLib import BRepBndLib
from OCP.TopAbs import TopAbs_FACE, TopAbs_EDGE, TopAbs_SOLID, TopAbs_REVERSED
from OCP.TopExp import TopExp, TopExp_Explorer
from OCP.TopoDS import TopoDS, TopoDS_Shape
from OCP.TopLoc import TopLoc_Location
from OCP.BRepCheck import BRepCheck_Analyzer
from OCP.BRepOffset import BRepOffset_MakeOffset, BRepOffset_Skin
from OCP.GeomAbs import GeomAbs_Intersection
from OCP.BRepAlgoAPI import BRepAlgoAPI_Fuse, BRepAlgoAPI_Cut, BRepAlgoAPI_Common
from OCP.BRepFilletAPI import BRepFilletAPI_MakeFillet, BRepFilletAPI_MakeChamfer
from OCP.BRepPrimAPI import BRepPrimAPI_MakeBox, BRepPrimAPI_MakeCylinder, BRepPrimAPI_MakeSphere
from OCP.gp import gp_Pnt, gp_Ax2, gp_Dir
from OCP.STEPControl import STEPControl_Reader, STEPControl_Writer, STEPControl_AsIs
from OCP.IFSelect import IFSelect_RetDone
from OCP.Interface import Interface_Static
from OCP.ShapeFix import ShapeFix_Shape
from OCP.BRepBuilderAPI import BRepBuilderAPI_Transform
from OCP.gp import gp_Trsf, gp_Vec

from .io import write_tess


def load(path):
    shape = TopoDS_Shape()
    if not BRepTools.Read_s(shape, path, BRep_Builder()):
        raise ValueError(f"No se pudo leer la forma {path}")
    return shape


def save(shape, path):
    os.makedirs(os.path.dirname(path), exist_ok=True)
    if not BRepTools.Write_s(shape, path):
        raise ValueError("No se pudo guardar la forma")
    return path


def _unique(shape, kind):
    """Sub-shapes in explorer order without repeats (a face reached twice through shared shells counts once)."""
    out = {}
    ex = TopExp_Explorer(shape, kind)
    while ex.More():
        item = ex.Current()
        out.setdefault(hash(item), item)
        ex.Next()
    return list(out.values())


def faces(shape):
    return [TopoDS.Face(f) for f in _unique(shape, TopAbs_FACE)]


def info(shape):
    props = GProp_GProps()
    BRepGProp.VolumeProperties_s(shape, props)
    box = Bnd_Box()
    BRepBndLib.Add_s(shape, box)
    lo, hi = box.CornerMin(), box.CornerMax()
    xmin, ymin, zmin, xmax, ymax, zmax = lo.X(), lo.Y(), lo.Z(), hi.X(), hi.Y(), hi.Z()
    nsolids = 0
    ex = TopExp_Explorer(shape, TopAbs_SOLID)
    while ex.More():
        nsolids += 1
        ex.Next()
    return {
        "volume_mm3": props.Mass(),
        "min": [xmin, ymin, zmin], "max": [xmax, ymax, zmax],
        "faces": len(faces(shape)), "solids": nsolids,
        "valid": BRepCheck_Analyzer(shape).IsValid(),
    }


def tessellate(shape, out_path, tol=0.005, angle=0.1, exact_normals=False):
    """Triangles of every face, with the face number. tol is the chordal deviation in mm."""
    BRepMesh_IncrementalMesh(shape, tol, False, angle, True)
    tris, ids, norms = [], [], []
    for fi, face in enumerate(faces(shape)):
        loc = TopLoc_Location()
        tri = BRep_Tool.Triangulation_s(face, loc)
        if tri is None:
            continue
        trsf = loc.Transformation()
        nodes = np.array([[p.X(), p.Y(), p.Z()] for p in (tri.Node(i).Transformed(trsf) for i in range(1, tri.NbNodes() + 1))])
        rev = face.Orientation() == TopAbs_REVERSED
        if exact_normals:
            surf = BRepAdaptor_Surface(face, False)
            nn = np.zeros_like(nodes)
            p, du, dv = gp_Pnt(), gp_Vec(), gp_Vec()
            for i in range(tri.NbNodes()):
                uv = tri.UVNode(i + 1)
                surf.D1(uv.X(), uv.Y(), p, du, dv)
                nn[i] = (du.Y() * dv.Z() - du.Z() * dv.Y(), du.Z() * dv.X() - du.X() * dv.Z(), du.X() * dv.Y() - du.Y() * dv.X())
            nn *= (-1 if rev else 1) / np.maximum(np.linalg.norm(nn, axis=1), 1e-12)[:, None]
        for i in range(1, tri.NbTriangles() + 1):
            a, b, c = tri.Triangle(i).Get()
            if rev:
                b, c = c, b
            tris.append(np.concatenate([nodes[a - 1], nodes[b - 1], nodes[c - 1]]))
            ids.append(fi)
            if exact_normals:
                norms.append(np.concatenate([nn[a - 1], nn[b - 1], nn[c - 1]]))
    if not tris:
        raise ValueError("La forma no tiene caras que teselar")
    write_tess(out_path, np.array(tris), np.array(ids), np.array(norms) if exact_normals else None)
    p = np.array(tris).reshape(-1, 3)
    return len(tris), p.min(0).tolist(), p.max(0).tolist()


def import_step(path):
    r = STEPControl_Reader()
    Interface_Static.SetCVal_s("xstep.cascade.unit", "MM")
    if r.ReadFile(path) != IFSelect_RetDone:
        raise ValueError("El STEP no se pudo leer")
    r.TransferRoots()
    shape = r.OneShape()
    if shape.IsNull():
        raise ValueError("El STEP no contiene geometría")
    fix = ShapeFix_Shape(shape)
    fix.Perform()
    return fix.Shape()


def export_step(shape, path):
    w = STEPControl_Writer()
    Interface_Static.SetCVal_s("write.step.unit", "MM")
    w.Transfer(shape, STEPControl_AsIs)
    if w.Write(path) != IFSelect_RetDone:
        raise ValueError("No se pudo escribir el STEP")
    return path


def box(sx, sy, sz, x, y, z):
    return BRepPrimAPI_MakeBox(gp_Pnt(x - sx / 2, y - sy / 2, z), sx, sy, sz).Shape()


def cylinder(d, h, x, y, z):
    return BRepPrimAPI_MakeCylinder(gp_Ax2(gp_Pnt(x, y, z), gp_Dir(0, 0, 1)), d / 2, h).Shape()


def sphere(d, x, y, z):
    return BRepPrimAPI_MakeSphere(gp_Pnt(x, y, z), d / 2).Shape()


def boolean(a, b, op):
    algo = {"union": BRepAlgoAPI_Fuse, "subtract": BRepAlgoAPI_Cut, "intersect": BRepAlgoAPI_Common}[op](a, b)
    algo.Build()
    if not algo.IsDone():
        raise ValueError("La operación booleana B-rep ha fallado")
    algo.SimplifyResult()
    return algo.Shape()


def move(shape, dx, dy, dz):
    t = gp_Trsf()
    t.SetTranslation(gp_Vec(dx, dy, dz))
    return BRepBuilderAPI_Transform(shape, t, True).Shape()


def tube(d, wall, h, x, y, z):
    return boolean(cylinder(d, h, x, y, z), cylinder(d - 2 * wall, h, x, y, z), "subtract")


def place(shape, d, r, scale=1.0, centre=True):
    """Moves (mm), turns (degrees, X then Y then Z) and scales, about the middle of the body or about the origin."""
    if not any(r) and scale == 1:
        return move(shape, *d)
    i = info(shape)
    p = [(a + b) / 2 for a, b in zip(i["min"], i["max"])] if centre else [0.0, 0.0, 0.0]
    c = [np.cos(np.radians(v)) for v in r]
    s = [np.sin(np.radians(v)) for v in r]
    rx = np.array([[1, 0, 0], [0, c[0], -s[0]], [0, s[0], c[0]]])
    ry = np.array([[c[1], 0, s[1]], [0, 1, 0], [-s[1], 0, c[1]]])
    rz = np.array([[c[2], -s[2], 0], [s[2], c[2], 0], [0, 0, 1]])
    A = scale * rz @ ry @ rx
    t = np.array(p) + np.array(d) - A @ np.array(p)
    return transform(shape, np.hstack([A, t[:, None]]).ravel())


def repeat(shape, matrices):
    """The body and its copies (a matrix each) as one: copies that touch are joined, the others stay as separate solids."""
    from OCP.BOPAlgo import BOPAlgo_BOP, BOPAlgo_Operation
    from OCP.ShapeUpgrade import ShapeUpgrade_UnifySameDomain
    if not matrices:
        return shape
    algo = BOPAlgo_BOP()
    algo.AddArgument(shape)
    for m in matrices:
        algo.AddTool(transform(shape, m))
    algo.SetOperation(BOPAlgo_Operation.BOPAlgo_FUSE)
    algo.SetRunParallel(True)
    algo.Perform()
    if algo.HasErrors():
        raise ValueError("No se han podido unir las copias")
    one = ShapeUpgrade_UnifySameDomain(algo.Shape(), True, True, False)
    one.Build()
    return one.Shape()


def pattern_linear(shape, n, d):
    return repeat(shape, [[1, 0, 0, d[0] * k, 0, 1, 0, d[1] * k, 0, 0, 1, d[2] * k] for k in range(1, int(n))])


def pattern_polar(shape, n, total, axis, c):
    n = int(n)
    step = total / n if abs(abs(total) - 360) < 1e-9 else (total / (n - 1) if n > 1 else 0)
    i = {"x": 0, "y": 1}.get(axis, 2)
    j, k = (i + 1) % 3, (i + 2) % 3
    out = []
    for q in range(1, n):
        a = np.radians(step * q)
        R = np.eye(3)
        R[j, j] = R[k, k] = np.cos(a)
        R[j, k], R[k, j] = -np.sin(a), np.sin(a)
        t = np.array(c) - R @ np.array(c)
        out.append(np.hstack([R, t[:, None]]).ravel())
    return repeat(shape, out)


def mirror(shape, plane, at, keep):
    from OCP.gp import gp_Ax2 as Ax2
    n = {"xz": (0, 1, 0), "xy": (0, 0, 1)}.get(plane, (1, 0, 0))
    t = gp_Trsf()
    t.SetMirror(Ax2(gp_Pnt(*[at * v for v in n]), gp_Dir(*n)))
    m = BRepBuilderAPI_Transform(shape, t, True).Shape()
    return boolean(shape, m, "union") if keep else m


def transform(shape, m):
    """General rigid transform: m = 12 values, the rows of [A | t] with p' = A·p + t (a rotation and a translation)."""
    t = gp_Trsf()
    t.SetValues(*[float(v) for v in m])
    return BRepBuilderAPI_Transform(shape, t, True).Shape()


def _edges_of_faces(shape, face_ids):
    fl = faces(shape)
    targets = range(len(fl)) if face_ids is None else face_ids
    edges = {}
    for fi in targets:
        if fi < 0 or fi >= len(fl):
            raise ValueError(f"La cara {fi} no existe (la forma tiene {len(fl)})")
        for e in _unique(fl[fi], TopAbs_EDGE):
            edges.setdefault(hash(e), e)
    return [TopoDS.Edge(e) for e in edges.values()]


def _faces_per_edge(shape):
    count = {}
    for f in faces(shape):
        for e in _unique(f, TopAbs_EDGE):
            count[hash(e)] = count.get(hash(e), 0) + 1
    return count


def fillet(shape, r, face_ids=None, chamfer=False):
    """Rounds (or chamfers) every edge of the given faces, or of the whole part."""
    mk = BRepFilletAPI_MakeChamfer(shape) if chamfer else BRepFilletAPI_MakeFillet(shape)
    # only edges shared by two faces can be rounded
    shared = _faces_per_edge(shape)
    n = 0
    for e in _edges_of_faces(shape, face_ids):
        if shared.get(hash(e), 0) == 2:
            mk.Add(r, e)
            n += 1
    if n == 0:
        raise ValueError("No hay aristas que redondear")
    mk.Build()
    if not mk.IsDone():
        raise ValueError("El redondeo ha fallado: prueba con un radio menor")
    return mk.Shape()


def allowance(shape, face_ids, t):
    """Machining allowance: moves the given faces outward by t and keeps the rest (neighbours stretch to meet them)."""
    fl = faces(shape)
    mk = BRepOffset_MakeOffset()
    mk.Initialize(shape, 0.0, 1e-4, BRepOffset_Skin, False, False, GeomAbs_Intersection, False, False)
    for fi in face_ids:
        if fi < 0 or fi >= len(fl):
            raise ValueError(f"La cara {fi} no existe")
        mk.SetOffsetOnFace(fl[fi], t)
    mk.MakeOffsetShape()
    if not mk.IsDone():
        raise ValueError("El sobreespesor no se pudo aplicar en esas caras")
    return mk.Shape()


# ---- transparency: every operation here runs in OpenCascade through build123d / OCP
from .trace import traced as _traced  # noqa: E402
_OCC = "OpenCascade (build123d)"
for _name, _op in [("load", "leer B-rep"), ("save", "guardar B-rep"), ("info", "propiedades de masa"),
                   ("tessellate", "teselado"), ("import_step", "importar STEP"), ("export_step", "exportar STEP"),
                   ("box", "caja"), ("cylinder", "cilindro"), ("sphere", "esfera"), ("boolean", "booleana"),
                   ("move", "mover"), ("transform", "transformar"), ("fillet", "redondeo/chaflán"),
                   ("allowance", "demasía (desplazar caras)")]:
    globals()[_name] = _traced(_OCC, _op)(globals()[_name])
