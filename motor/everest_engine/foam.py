"""OpenFOAM for EVEREST's CFD studies (tramo 6): laminar or turbulent (k-ω SST) steady flow with simpleFoam.

The fluid domain arrives as an STL (from PicoGK) with the inlet/outlet triangles picked in EVEREST. This module writes a
complete case (blockMesh background, snappyHexMesh on the STL with one patch per inlet and outlet, boundary
conditions, function objects that measure each patch), runs it, and brings back Δp, flow rates and the fields.

Where OpenFOAM runs: on Linux natively («openfoam» package, OpenFOAM.com v1912+); on Windows inside WSL (Ubuntu with
«sudo apt install openfoam»). Nothing is installed by EVEREST.
"""
import math
import os
import re
import shutil
import struct
import subprocess
import sys
import time

import numpy as np

from . import progress
from .io import read_tris, write_field
from .trace import span

LIB = "OpenFOAM (simpleFoam, snappyHexMesh)"
BASHRC = ["/usr/share/openfoam/etc/bashrc", "/usr/lib/openfoam/openfoam/etc/bashrc", "/opt/openfoam/etc/bashrc"]
_found = None


def _win():
    return sys.platform.startswith("win")


def _wsl_path(p):
    p = os.path.abspath(p)
    return "/mnt/" + p[0].lower() + p[2:].replace("\\", "/") if _win() else p


def _bash(cmd, cwd, log=None, on_line=None):
    """Runs a command in an OpenFOAM shell (WSL on Windows), streaming its output."""
    script = (f"for b in {' '.join(BASHRC)}; do if [ -f $b ]; then . $b >/dev/null 2>&1; break; fi; done; "
              f"export OMPI_ALLOW_RUN_AS_ROOT=1 OMPI_ALLOW_RUN_AS_ROOT_CONFIRM=1; cd '{_wsl_path(cwd)}' && {cmd}")
    argv = ["wsl.exe", "-e", "bash", "-lc", script] if _win() else ["bash", "-lc", script]
    flags = subprocess.CREATE_NO_WINDOW if _win() else 0
    p = subprocess.Popen(argv, stdout=subprocess.PIPE, stderr=subprocess.STDOUT, text=True, errors="replace", creationflags=flags)
    out = []
    for line in p.stdout:
        out.append(line)
        if log:
            log.write(line)
        if on_line:
            on_line(line)
    p.wait()
    return p.returncode, "".join(out)


def available():
    """OpenFOAM version string, or None. Cached for the session."""
    global _found
    if _found is not None:
        return _found or None
    try:
        code, out = _bash("echo FOAMVER=$WM_PROJECT_VERSION; command -v simpleFoam snappyHexMesh blockMesh", os.getcwd() if not _win() else os.environ.get("TEMP", "C:\\"))
        m = re.search(r"FOAMVER=(\S+)", out)
        ok = m and "simpleFoam" in out and "snappyHexMesh" in out
        _found = m.group(1) if ok else ""
    except Exception:
        _found = ""
    return _found or None


def info(_args=None):
    v = available()
    return {"available": bool(v), "version": v,
            "how": "En Windows: abre PowerShell como administrador y ejecuta «wsl --install -d Ubuntu»; luego, en Ubuntu, "
                   "«sudo apt update && sudo apt install -y openfoam». En Linux: «sudo apt install openfoam»."}


# ---------------------------------------------------------------- STL with patches

def _read_stl(path):
    with open(path, "rb") as f:
        data = f.read()
    if data[:5].lower() == b"solid" and b"facet" in data[:400]:
        v = [list(map(float, l.split()[1:4])) for l in data.decode(errors="ignore").splitlines() if l.strip().startswith("vertex")]
        return np.array(v).reshape(-1, 3, 3)
    n = struct.unpack("<I", data[80:84])[0]
    rec = np.frombuffer(data[84:84 + 50 * n], dtype=np.dtype([("n", "<f4", 3), ("v", "<f4", 9), ("a", "<u2")]))
    return rec["v"].reshape(-1, 3, 3).astype(float)


def _patches(T, conds, h):
    """Assigns each STL triangle to an inlet, an outlet or the walls (nearest picked triangle, facing the same way)."""
    from scipy.spatial import cKDTree
    cen = T.mean(1)
    nrm = np.cross(T[:, 1] - T[:, 0], T[:, 2] - T[:, 0])
    nrm /= np.maximum(np.linalg.norm(nrm, axis=1), 1e-30)[:, None]
    label = np.full(len(T), "walls", dtype=object)
    names = []
    for c in conds:
        P = read_tris(c["tris"])
        if len(P) == 0:
            continue
        pc = P.mean(1)
        pn = np.cross(P[:, 1] - P[:, 0], P[:, 2] - P[:, 0])
        pn /= np.maximum(np.linalg.norm(pn, axis=1), 1e-30)[:, None]
        d, i = cKDTree(pc).query(cen)
        # a picked face of the voxel surface may sit up to half a cell from the smooth STL
        ext = max(np.linalg.norm(P - pc[:, None, :], axis=2).max(), h)
        ok = (d < ext + 0.75 * h) & (np.abs((nrm * pn[i]).sum(1)) > 0.8)
        name = f"{'inlet' if c['kind'] == 'entrada' else 'outlet'}{sum(1 for n in names if n[1]['kind'] == c['kind'])}"
        label[ok] = name
        names.append((name, c, pn[i[ok]].mean(0) if ok.any() else np.array([0, 0, 1.0]), float(np.linalg.norm(np.cross(T[ok, 1] - T[ok, 0], T[ok, 2] - T[ok, 0]), axis=1).sum() / 2)))
        if not ok.any():
            raise ValueError(f"«{c['name']}» no se encuentra en la superficie del fluido para OpenFOAM")
    return label, names


def _write_stl(path, T, label):
    with open(path, "w") as f:
        for name in sorted(set(label)):
            f.write(f"solid {name}\n")
            for t in T[label == name]:
                n = np.cross(t[1] - t[0], t[2] - t[0]); n /= max(np.linalg.norm(n), 1e-30)
                f.write(f" facet normal {n[0]:.6e} {n[1]:.6e} {n[2]:.6e}\n  outer loop\n")
                for v in t:
                    f.write(f"   vertex {v[0]:.9e} {v[1]:.9e} {v[2]:.9e}\n")
                f.write("  endloop\n endfacet\n")
            f.write(f"endsolid {name}\n")


# ---------------------------------------------------------------- case files

HEADER = """FoamFile
{{
    version 2.0; format ascii; class {cls}; object {obj};
}}
"""


def _w(case, rel, cls, obj, body):
    p = os.path.join(case, rel)
    os.makedirs(os.path.dirname(p), exist_ok=True)
    with open(p, "w", newline="\n") as f:
        f.write(HEADER.format(cls=cls, obj=obj) + body)


def _patch_list(path, patch):
    """Values of one patch in an ASCII field file (list or uniform)."""
    with open(path) as f:
        t = f.read()
    m = re.search(r"\b" + re.escape(patch) + r"\s*\{(.*?)\n    \}", t[t.index("boundaryField"):], re.S)
    if not m:
        return np.zeros(0)
    b = m.group(1)
    m = re.search(r"\bvalue\s+nonuniform\s+List<scalar>\s*(\d+)\s*\((.*?)\)", b, re.S)
    if m:
        return np.array(m.group(2).split(), float)
    m = re.search(r"\bvalue\s+uniform\s+([-+.\deE]+)", b)
    return np.array([float(m.group(1))]) if m and float(m.group(1)) else np.zeros(0)


def _settled(case, patches, rho):
    """Flow of every opening and pressure drop at the iterations kept on disk, and how much they still move (%): what tells
    whether the answer has settled, whatever the residuals do."""
    procs = sorted(d for d in os.listdir(case) if re.fullmatch(r"processor\d+", d)) or ["."]
    its = sorted(int(d) for d in os.listdir(os.path.join(case, procs[0])) if d.isdigit() and int(d) > 0)
    its = [t for t in its if all(os.path.exists(os.path.join(case, p, str(t), "phi")) for p in procs)]
    if len(its) < 2:
        return None
    flows, dp = {}, []
    for nm, c, *_ in patches:
        flows[c["name"]] = [abs(sum(float(_patch_list(os.path.join(case, p, str(t), "phi"), f"fluid_{nm}").sum()) for p in procs)) * 60000 for t in its]
        if nm.startswith("inlet"):
            ps = [np.concatenate([_patch_list(os.path.join(case, p, str(t), "p"), f"fluid_{nm}") for p in procs]) for t in its]
            dp = [float(x.mean()) * rho for x in ps] if all(len(x) for x in ps) else []     # a zero-gradient patch stores no values
    q0 = max(max(v) for v in flows.values()) or 1e-30
    return {"iterations": its, "flows_l_min": flows, "pressure_pa": dp, "window": its[-1] - its[0],
            "flow_change_pct": max(float(np.ptp(v)) for v in flows.values()) / q0 * 100,
            "pressure_change_pct": float(np.ptp(dp)) / max(abs(dp[-1]), 1e-30) * 100 if dp else 0.0}


def _case(case, lo, hi, h, inside, patches, nu, turb, iters, procs, ks=0.0, monitor=False, level=1):
    n = [max(4, int(math.ceil((hi[k] - lo[k]) / h))) for k in range(3)]
    _w(case, "system/blockMeshDict", "dictionary", "blockMeshDict", f"""
convertToMeters 1;
vertices ( ({lo[0]} {lo[1]} {lo[2]}) ({hi[0]} {lo[1]} {lo[2]}) ({hi[0]} {hi[1]} {lo[2]}) ({lo[0]} {hi[1]} {lo[2]})
           ({lo[0]} {lo[1]} {hi[2]}) ({hi[0]} {lo[1]} {hi[2]}) ({hi[0]} {hi[1]} {hi[2]}) ({lo[0]} {hi[1]} {hi[2]}) );
blocks ( hex (0 1 2 3 4 5 6 7) ({n[0]} {n[1]} {n[2]}) simpleGrading (1 1 1) );
boundary ( background {{ type patch; faces ( (0 3 2 1) (4 5 6 7) (0 1 5 4) (2 3 7 6) (0 4 7 3) (1 2 6 5) ); }} );
""")
    regions = "\n".join(f"                {nm} {{ level ({level} {level}); patchInfo {{ type patch; }} }}" for nm, *_ in patches)
    _w(case, "system/snappyHexMeshDict", "dictionary", "snappyHexMeshDict", f"""
castellatedMesh true; snap true; addLayers false;
geometry {{ fluid.stl {{ type triSurfaceMesh; name fluid; }} }};
castellatedMeshControls
{{
    maxLocalCells 2000000; maxGlobalCells 20000000; minRefinementCells 0; nCellsBetweenLevels 2; maxLoadUnbalance 0.1;
    features ();
    refinementSurfaces
    {{
        fluid
        {{
            level ({level} {level});
            patchInfo {{ type wall; }}
            regions
            {{
{regions}
            }}
        }}
    }}
    resolveFeatureAngle 30; refinementRegions {{}};
    locationInMesh ({inside[0]} {inside[1]} {inside[2]});
    allowFreeStandingZoneFaces true;
}}
snapControls {{ nSmoothPatch 3; tolerance 2.0; nSolveIter 50; nRelaxIter 5; nFeatureSnapIter 10; implicitFeatureSnap true; explicitFeatureSnap false; multiRegionFeatureSnap false; }}
addLayersControls {{ relativeSizes true; layers {{}}; expansionRatio 1.2; finalLayerThickness 0.3; minThickness 0.1; nGrow 0; featureAngle 60;
    nRelaxIter 3; nSmoothSurfaceNormals 1; nSmoothNormals 3; nSmoothThickness 10; maxFaceThicknessRatio 0.5; maxThicknessToMedialRatio 0.3;
    minMedianAxisAngle 90; nBufferCellsNoExtrude 0; nLayerIter 50; }}
meshQualityControls {{ maxNonOrtho 65; maxBoundarySkewness 20; maxInternalSkewness 4; maxConcave 80; minVol 1e-30; minTetQuality 1e-30;
    minArea -1; minTwist 0.02; minDeterminant 0.001; minFaceWeight 0.05; minVolRatio 0.01; minTriangleTwist -1; nSmoothScale 4; errorReduction 0.75; }}
mergeTolerance 1e-6;
""")
    _w(case, "system/controlDict", "dictionary", "controlDict", f"""
application simpleFoam; startFrom latestTime; startTime 0; stopAt endTime; endTime {iters}; deltaT 1;
writeControl timeStep; writeInterval {max(1, iters // 12) if monitor else iters}; purgeWrite {4 if monitor else 1}; writeFormat ascii; writePrecision 8; writeCompression off;
timeFormat general; timePrecision 6; runTimeModifiable true;
""")
    _w(case, "system/fvSchemes", "dictionary", "fvSchemes", """
ddtSchemes { default steadyState; }
gradSchemes { default Gauss linear; grad(U) cellLimited Gauss linear 1; }
divSchemes { default none; div(phi,U) bounded Gauss linearUpwind grad(U); div(phi,k) bounded Gauss upwind; div(phi,omega) bounded Gauss upwind;
    div((nuEff*dev2(T(grad(U))))) Gauss linear; }
laplacianSchemes { default Gauss linear limited corrected 0.5; }
interpolationSchemes { default linear; }
snGradSchemes { default limited corrected 0.5; }
wallDist { method meshWave; }
""")
    _w(case, "system/fvSolution", "dictionary", "fvSolution", """
solvers
{
    p { solver GAMG; smoother GaussSeidel; tolerance 1e-7; relTol 0.05; }
    "(U|k|omega)" { solver smoothSolver; smoother symGaussSeidel; tolerance 1e-8; relTol 0.1; }
}
SIMPLE { nNonOrthogonalCorrectors 1; consistent yes; residualControl { p 1e-5; U 1e-6; "(k|omega)" 1e-6; } }
relaxationFactors { equations { U 0.9; ".*" 0.9; } fields { p 0.9; } }
""")
    # split along the longest side (scotch is not always built in the distribution packages)
    ax = int(np.argmax(np.asarray(hi) - np.asarray(lo)))
    nn = ["1", "1", "1"]; nn[ax] = str(procs)
    _w(case, "system/decomposeParDict", "dictionary", "decomposeParDict",
       f"numberOfSubdomains {procs};\nmethod simple;\nsimpleCoeffs {{ n ({' '.join(nn)}); delta 0.001; }}\n")
    _w(case, "constant/transportProperties", "dictionary", "transportProperties", f"transportModel Newtonian;\nnu {nu:.8e};\n")
    tp = "simulationType laminar;\n" if turb == "laminar" else "simulationType RAS;\nRAS { RASModel kOmegaSST; turbulence on; printCoeffs on; }\n"
    _w(case, "constant/turbulenceProperties", "dictionary", "turbulenceProperties", tp)
    _w(case, "constant/momentumTransport", "dictionary", "momentumTransport", tp)
    # boundary conditions
    U_b, p_b, k_b, w_b, nut_b = [], [], [], [], []
    for nm, c, nrm, area in patches:
        if nm.startswith("inlet"):
            Dh = math.sqrt(4 * area / math.pi)
            if c.get("dir") == "caudal":
                U_b.append(f"    fluid_{nm} {{ type flowRateInletVelocity; volumetricFlowRate {float(c['value']) / 60000:.8e}; extrapolateProfile no; value uniform (0 0 0); }}")
                Uin = float(c["value"]) / 60000 / max(area, 1e-30)
            else:
                U_b.append(f"    fluid_{nm} {{ type surfaceNormalFixedValue; refValue uniform {-float(c['value']):.8e}; value uniform (0 0 0); }}")
                Uin = float(c["value"])
            p_b.append(f"    fluid_{nm} {{ type zeroGradient; }}")
            k_in = 1.5 * (0.05 * Uin) ** 2
            k_b.append(f"    fluid_{nm} {{ type fixedValue; value uniform {k_in:.6e}; }}")
            w_b.append(f"    fluid_{nm} {{ type fixedValue; value uniform {math.sqrt(k_in) / (0.09 ** 0.25 * 0.07 * Dh):.6e}; }}")
            nut_b.append(f"    fluid_{nm} {{ type calculated; value uniform 0; }}")
        else:
            U_b.append(f"    fluid_{nm} {{ type pressureInletOutletVelocity; value uniform (0 0 0); }}")
            p_b.append(f"    fluid_{nm} {{ type fixedValue; value uniform {float(c.get('value', 0.0)) / c['_rho']:.8e}; }}")
            k_b.append(f"    fluid_{nm} {{ type inletOutlet; inletValue uniform 1e-8; value uniform 1e-8; }}")
            w_b.append(f"    fluid_{nm} {{ type inletOutlet; inletValue uniform 1; value uniform 1; }}")
            nut_b.append(f"    fluid_{nm} {{ type calculated; value uniform 0; }}")
    _w(case, "0/U", "volVectorField", "U", "dimensions [0 1 -1 0 0 0 0];\ninternalField uniform (0 0 0);\nboundaryField\n{\n" + "\n".join(U_b) +
       "\n    \".*walls\" { type noSlip; }\n}\n")
    _w(case, "0/p", "volScalarField", "p", "dimensions [0 2 -2 0 0 0 0];\ninternalField uniform 0;\nboundaryField\n{\n" + "\n".join(p_b) +
       "\n    \".*walls\" { type zeroGradient; }\n}\n")
    if turb != "laminar":
        _w(case, "0/k", "volScalarField", "k", "dimensions [0 2 -2 0 0 0 0];\ninternalField uniform 1e-6;\nboundaryField\n{\n" + "\n".join(k_b) +
           "\n    \".*walls\" { type kqRWallFunction; value uniform 0; }\n}\n")
        _w(case, "0/omega", "volScalarField", "omega", "dimensions [0 0 -1 0 0 0 0];\ninternalField uniform 1;\nboundaryField\n{\n" + "\n".join(w_b) +
           "\n    \".*walls\" { type omegaWallFunction; value uniform 1; }\n}\n")
        _w(case, "0/nut", "volScalarField", "nut", "dimensions [0 2 -1 0 0 0 0];\ninternalField uniform 0;\nboundaryField\n{\n" + "\n".join(nut_b) +
           "\n    \".*walls\" { type " + (f"nutURoughWallFunction; roughnessHeight {ks / 1000:.6e}; roughnessConstant 0.5; roughnessFactor 1" if ks > 0 else "nutkWallFunction") + "; value uniform 0; }\n}\n")


def _read_vtp(path):
    """Points, polygons and cell data of an ASCII VTK PolyData file written by foamToVTK."""
    import xml.etree.ElementTree as ET
    root = ET.parse(path).getroot()
    piece = root.find(".//Piece")
    def arr(el):
        return np.array(el.text.split(), dtype=float) if el is not None and el.text else np.zeros(0)
    pts = arr(piece.find("Points/DataArray")).reshape(-1, 3)
    polys = piece.find("Polys")
    conn = arr(polys.find("DataArray[@Name='connectivity']")).astype(int)
    offs = arr(polys.find("DataArray[@Name='offsets']")).astype(int)
    cd = {}
    for da in piece.findall("CellData/DataArray"):
        v = arr(da); nc = int(da.get("NumberOfComponents", "1"))
        cd[da.get("Name")] = v.reshape(-1, nc) if nc > 1 else v
    return pts, conn, offs, cd


def _patch_values(path, rho):
    """Area-averaged static pressure (Pa) and the flow out through the patch (m³/s; negative = in)."""
    pts, conn, offs, cd = _read_vtp(path)
    start = np.concatenate([[0], offs[:-1]])
    A = np.zeros(len(offs)); N = np.zeros((len(offs), 3))
    for k, (a, b) in enumerate(zip(start, offs)):
        P = pts[conn[a:b]]
        v = np.zeros(3)
        for m in range(1, len(P) - 1):
            v += np.cross(P[m] - P[0], P[m + 1] - P[0]) / 2
        A[k] = np.linalg.norm(v); N[k] = v
    p = cd["p"] * rho
    U = cd["U"]
    return float((p * A).sum() / max(A.sum(), 1e-30)), float((U * N).sum()), float(A.sum())


# ---------------------------------------------------------------- the study

def study(args):
    t0 = time.time()
    ver = available()
    if not ver:
        raise ValueError("OpenFOAM no está instalado. " + info()["how"])
    rho, mu = float(args["fluid_rho"]), float(args["fluid_mu"])
    h = float(args["h"]) / 1000
    case = args["work"]
    shutil.rmtree(case, ignore_errors=True)
    os.makedirs(os.path.join(case, "constant", "triSurface"), exist_ok=True)
    conds = [c for c in args["conditions"] if c["kind"] in ("entrada", "salida")]
    for c in conds:
        c["_rho"] = rho
    with span(LIB, "preparar el caso (superficie con entradas y salidas)"):
        T = _read_stl(args["stl"])
        label, patches = _patches(T, conds, float(args["h"]))
        _write_stl(os.path.join(case, "constant", "triSurface", "fluid.stl"), T / 1000, label)
        occ = np.load(args["fluid"]).astype(bool)
        k, j, i = np.argwhere(occ)[len(np.argwhere(occ)) // 2]
        o = np.asarray(args["origin"], float)
        inside = (o + (np.array([i, j, k]) + 0.5) * float(args["h"])) / 1000
        lo = np.asarray(args["min_mm"]) / 1000 - 2 * h
        hi = np.asarray(args["max_mm"]) / 1000 + 2 * h
        # cell size of the background: the target times 2^level (snappy refines the surface that many levels)
        procs = max(1, min(os.cpu_count() or 1, int(args.get("processes", os.cpu_count() or 1))))
        level = max(1, int(args.get("background_level", 1)))
        _case(case, lo, hi, 2 ** level * h, inside, patches, mu / rho, args.get("turbulence", "laminar"), int(args.get("iterations", 500)), procs, float(args.get("roughness_ks_mm", 0) or 0), bool(args.get("monitor")), level)
    log = open(os.path.join(case, "everest.log"), "w")
    steps = [("blockMesh", "malla de fondo"), ("snappyHexMesh -overwrite", "malla del fluido (snappyHexMesh)")]
    for cmd, what in steps:
        progress.report(f"OpenFOAM: {what}", 0.05)
        with span(LIB, what):
            code, out = _bash(cmd, case, log)
        if code != 0:
            raise ValueError(f"OpenFOAM falló en {cmd.split()[0]}: " + out.strip().splitlines()[-1][:300] if out.strip() else "sin salida")
    iters = int(args.get("iterations", 500))
    par = procs > 1 and shutil.which("mpirun") is not None and not _win()
    t_run = time.time()

    def line(l):
        m = re.match(r"^Time = (\d+)", l)
        if m:
            n = int(m.group(1))
            progress.report(f"OpenFOAM simpleFoam: iteración {n}/{iters}", 0.1 + 0.85 * n / iters)
    with span(LIB, f"simpleFoam ({'laminar' if args.get('turbulence', 'laminar') == 'laminar' else 'k-ω SST'}, {procs if par else 1} procesos)"):
        if par:
            dc, _ = _bash("decomposePar -force", case, log)
            par = dc == 0
        if par:
            code, out = _bash(f"mpirun --oversubscribe -np {procs} simpleFoam -parallel", case, log, line)
            if code == 0:
                _bash("reconstructPar -latestTime", case, log)
        else:
            code, out = _bash("simpleFoam", case, log, line)
    if code != 0:
        tail = "\n".join(out.strip().splitlines()[-6:])
        raise ValueError("simpleFoam falló: " + tail[-400:])
    converged = "SIMPLE solution converged" in out
    n_iter = max([int(x) for x in re.findall(r"^Time = (\d+)", out, re.M)] or [0])
    with span(LIB, "exportar resultados (foamToVTK)"):
        _bash("foamToVTK -ascii -poly-decomp -latestTime -overwrite", case, log)
    vdir = max((os.path.join(case, "VTK", d) for d in os.listdir(os.path.join(case, "VTK")) if os.path.isdir(os.path.join(case, "VTK", d))), key=os.path.getmtime)
    # patch measurements
    res_in, res_out = [], []
    for nm, c, nrm, area in patches:
        pa, q, area = _patch_values(os.path.join(vdir, "boundary", f"fluid_{nm}.vtp"), rho)
        Dh = math.sqrt(4 * area / math.pi)
        r_ = {"name": c["name"], "flow_l_min": abs(q) * 60000, "mean_pressure_pa": pa, "area_mm2": area * 1e6,
              "velocity_m_s": abs(q) / area if area else 0, "reynolds": rho * abs(q) / max(area, 1e-30) * Dh / mu}
        (res_in if nm.startswith("inlet") else res_out).append(r_)
    p_out = np.mean([o_["mean_pressure_pa"] for o_ in res_out]) if res_out else 0.0
    for r_ in res_in:
        r_["pressure_drop_pa"] = r_["mean_pressure_pa"] - p_out
    log.close()
    vmax, ncells = _fields(vdir, args, rho)
    qin = sum(r_["flow_l_min"] for r_ in res_in); qout = sum(r_["flow_l_min"] for r_ in res_out)
    warn = []
    if not converged:
        warn.append(f"OpenFOAM no llegó a los residuos pedidos en {n_iter} iteraciones: sube las iteraciones y comprueba que Δp ya no cambia")
    re_max = max((r_["reynolds"] for r_ in res_in), default=0)
    if args.get("turbulence", "laminar") == "laminar" and re_max > 2300:
        warn.append(f"Reynolds {re_max:.0f}: el flujo es probablemente turbulento, usa «CFD turbulento»")
    info_ = {"solver": f"OpenFOAM {ver} simpleFoam ({'laminar' if args.get('turbulence', 'laminar') == 'laminar' else 'RANS k-ω SST'}), malla snappyHexMesh"
                       + (f", {procs} procesos MPI" if par else ""),
             "element": "Poliedros de snappyHexMesh", "elements": ncells, "nodes": 0, "dofs": ncells * 4, "h_mm": float(args["h"]),
             "quality_min": 1.0, "quality_mean": 1.0, "quality_bad_pct": 0.0, "mesh_ms": 0.0, "solve_ms": (time.time() - t_run) * 1000,
             "total_ms": (time.time() - t0) * 1000, "iterations": n_iter, "converged": converged, "case": case,
             "mass_balance_pct": abs(qin - qout) / max(qin, 1e-30) * 100}
    return {"inlets": res_in, "outlets": res_out, "pressure_drop_pa": max((r_["pressure_drop_pa"] for r_ in res_in), default=0.0),
            "max_velocity_m_s": vmax, "flow_in_l_min": qin, "flow_out_l_min": qout, "energy": {}, "warnings": warn, "solver_card": info_, "history": _settled(case, patches, rho) if args.get("monitor") else None}


def _fields(vdir, args, rho):
    """Reads the VTK export: wall surface with p and |U| for the viewer; the volume (tetrahedra, hexahedra…) for sections."""
    import meshio
    internal = os.path.join(vdir, "internal.vtu")
    if not os.path.exists(internal):
        raise ValueError("No se encontraron los resultados de OpenFOAM (VTK)")
    m = meshio.read(internal)
    pts = np.asarray(m.points) * 1000
    def cell_to_point(name, vec=False):
        if name in m.point_data:
            v = np.asarray(m.point_data[name])
        else:
            data = m.cell_data[name]
            acc = np.zeros((len(pts),) + ((3,) if vec else ())); cnt = np.zeros(len(pts))
            for blk, vals in zip(m.cells, data):
                vals = np.asarray(vals)
                for col in range(blk.data.shape[1]):
                    np.add.at(acc, blk.data[:, col], vals); np.add.at(cnt, blk.data[:, col], 1)
            v = acc / np.maximum(cnt, 1)[(slice(None),) + ((None,) if vec else ())]
        return v
    U = cell_to_point("U", True)
    p = cell_to_point("p") * rho
    vm = np.linalg.norm(U, axis=1)
    fields = {"velocidad": vm, "presion": p}
    # volume cells as tetrahedra and hexahedra (sections need them)
    cells = []
    for blk in m.cells:
        t, d = blk.type, blk.data
        if t in ("tetra", "hexahedron"):
            cells.append((t, d))
        elif t == "wedge":
            cells.append(("tetra", np.concatenate([d[:, [0, 1, 2, 3]], d[:, [1, 2, 3, 4]], d[:, [2, 3, 4, 5]]])))
        elif t == "pyramid":
            cells.append(("tetra", np.concatenate([d[:, [0, 1, 2, 4]], d[:, [0, 2, 3, 4]]])))
    meshio.write(args["vtu"], meshio.Mesh(pts, cells, point_data=fields))
    # outer surface of the volume mesh for display (faces used by one cell only)
    tris = []
    quads = []
    for t, d in cells:
        loc = [[0, 2, 1], [0, 1, 3], [1, 2, 3], [0, 3, 2]] if t == "tetra" else \
              [[0, 3, 2, 1], [4, 5, 6, 7], [0, 1, 5, 4], [1, 2, 6, 5], [2, 3, 7, 6], [3, 0, 4, 7]]
        (tris if t == "tetra" else quads).extend(d[:, f] for f in loc)
    keep = []
    for group, width in ((tris, 3), (quads, 4)):
        if group:
            F = np.concatenate(group)
            _, first, count = np.unique(np.sort(F, axis=1), axis=0, return_index=True, return_counts=True)
            F = F[first[count == 1]]
            keep += [F] if width == 3 else [F[:, [0, 1, 2]], F[:, [0, 2, 3]]]
    tris = np.concatenate(keep) if keep else np.zeros((0, 3), np.int64)
    write_field(args["field"], pts, np.array(tris, dtype=np.int64).reshape(-1, 3), fields)
    return float(vm.max()), int(sum(len(b.data) for b in m.cells))
