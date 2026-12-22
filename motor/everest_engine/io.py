"""Binary files shared with Everest (C#). Little endian throughout."""
import struct
import numpy as np


def write_tess(path, tris, faces, normals=None):
    """EVT1: u32 n, float32[n*9] triangle corners, int32[n] B-rep face of each triangle; optional float32[n*9] exact
    surface normals at the corners."""
    tris = np.ascontiguousarray(tris, dtype="<f4").reshape(-1, 9)
    faces = np.ascontiguousarray(faces, dtype="<i4")
    with open(path, "wb") as f:
        f.write(b"EVT1")
        f.write(struct.pack("<I", len(tris)))
        f.write(tris.tobytes())
        f.write(faces.tobytes())
        if normals is not None:
            f.write(np.ascontiguousarray(normals, dtype="<f4").reshape(-1, 9).tobytes())


def read_tris(path):
    """Triangle soup written by Everest: EVS1, u32 n, float32[n*9]."""
    with open(path, "rb") as f:
        assert f.read(4) == b"EVS1", "fichero de triángulos no válido"
        (n,) = struct.unpack("<I", f.read(4))
        return np.frombuffer(f.read(36 * n), dtype="<f4").reshape(n, 3, 3).astype(float)


def write_field(path, points, tris, fields):
    """EVF1: u32 np, u32 nt, u32 nf; float32[np*3]; u32[nt*3]; per field: u16 len, utf8 name, u8 k (1 or 3), float32[np*k]."""
    points = np.ascontiguousarray(points, dtype="<f4").reshape(-1, 3)
    tris = np.ascontiguousarray(tris, dtype="<u4").reshape(-1, 3)
    with open(path, "wb") as f:
        f.write(b"EVF1")
        f.write(struct.pack("<III", len(points), len(tris), len(fields)))
        f.write(points.tobytes())
        f.write(tris.tobytes())
        for name, data in fields.items():
            data = np.asarray(data, dtype="<f4")
            k = 1 if data.ndim == 1 else data.shape[1]
            b = name.encode("utf-8")
            f.write(struct.pack("<H", len(b)))
            f.write(b)
            f.write(struct.pack("<B", k))
            f.write(np.ascontiguousarray(data.reshape(len(points), k)).tobytes())


def boundary_triangles(cells_by_type):
    """Outer surface of a volume mesh as triangles (faces used by exactly one cell). Quadratic cells use corner nodes."""
    faces = {}
    tet_f = [(0, 2, 1), (0, 1, 3), (1, 2, 3), (0, 3, 2)]
    hex_f = [(0, 3, 2, 1), (4, 5, 6, 7), (0, 1, 5, 4), (1, 2, 6, 5), (2, 3, 7, 6), (3, 0, 4, 7)]
    out = []
    for ctype, cells in cells_by_type:
        if ctype.startswith("triangle"):
            out.extend(cells[:, :3].tolist())
            continue
        if ctype.startswith("tetra"):
            local = tet_f
        elif ctype.startswith("hexahedron"):
            local = hex_f
        else:
            continue
        for c in cells:
            for lf in local:
                fv = tuple(int(c[i]) for i in lf)
                key = tuple(sorted(fv))
                if key in faces:
                    faces[key] = None
                else:
                    faces[key] = fv
    for fv in faces.values():
        if fv is None:
            continue
        if len(fv) == 3:
            out.append(list(fv))
        else:
            out.append([fv[0], fv[1], fv[2]])
            out.append([fv[0], fv[2], fv[3]])
    return np.array(out, dtype=np.int64).reshape(-1, 3)
