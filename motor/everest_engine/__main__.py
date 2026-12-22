"""Engine loop: one JSON request per line on stdin, one JSON response per line on the original stdout.
OpenCascade and gmsh print to the C-level stdout, so fd 1 is pointed at stderr and responses use a private copy."""
import json
import os
import sys
import time
import traceback


def versions():
    """Version of every library the engine uses, for the transparency panel."""
    from importlib import metadata
    out = {}
    for name in ["build123d", "cadquery-ocp", "gmsh", "scikit-fem", "scipy", "numpy", "pyamg", "meshio", "pypardiso", "mkl"]:
        try:
            out[name] = metadata.version(name)
        except metadata.PackageNotFoundError:
            pass
    return out


def main():
    out = os.fdopen(os.dup(1), "w", encoding="utf-8", buffering=1)
    os.dup2(2, 1)
    sys.stdout = sys.stderr
    from . import brep, fea  # heavy imports after the redirect
    from . import trace, progress

    def shape_result(shape, out_path, tol=0.005, freeform=False):
        brep.save(shape, out_path)
        props = brep.info(shape)  # before meshing: the bounding box would otherwise include the triangulation tolerance
        tess = out_path + ".evt"
        # exact normals for the viewer: also for a freeform body after drilling or joining it
        n, lo, hi = brep.tessellate(shape, tess, tol, 0.2 if freeform else 0.1, freeform or props["faces"] > 600)
        if freeform or max(abs(a - b) for a, b in zip(props["min"] + props["max"], lo + hi)) > 5 * tol + 0.02:
            # the quick box follows the control points, which lie outside a freeform surface
            props.update(min=lo, max=hi)
        return {**props, "brep": out_path, "tess": tess, "triangles": n}

    def run(cmd, a):
        if cmd == "ping":
            return {"engine": "everest-engine 0.2", "python": sys.version.split()[0], "versions": versions()}
        if cmd == "brep.import_step":
            return shape_result(brep.import_step(a["path"]), a["out"], a.get("tol", 0.005))
        if cmd == "brep.box":
            return shape_result(brep.box(a["sx"], a["sy"], a["sz"], a["x"], a["y"], a["z"]), a["out"])
        if cmd == "brep.cylinder":
            return shape_result(brep.cylinder(a["d"], a["h"], a["x"], a["y"], a["z"]), a["out"])
        if cmd == "brep.tube":
            return shape_result(brep.tube(a["d"], a["wall"], a["h"], a["x"], a["y"], a["z"]), a["out"])
        if cmd == "brep.sphere":
            return shape_result(brep.sphere(a["d"], a["x"], a["y"], a["z"]), a["out"])
        if cmd == "brep.move":
            return shape_result(brep.place(brep.load(a["shape"]), (a["dx"], a["dy"], a["dz"]), (a.get("rx", 0), a.get("ry", 0), a.get("rz", 0)), a.get("scale", 1), a.get("centre", True)), a["out"])
        if cmd == "brep.transform":
            return shape_result(brep.transform(brep.load(a["shape"]), a["m"]), a["out"])
        if cmd == "brep.pattern_linear":
            return shape_result(brep.pattern_linear(brep.load(a["shape"]), a["count"], (a["dx"], a["dy"], a["dz"])), a["out"])
        if cmd == "brep.pattern_polar":
            return shape_result(brep.pattern_polar(brep.load(a["shape"]), a["count"], a["angle"], a["axis"], (a["cx"], a["cy"], a["cz"])), a["out"])
        if cmd == "brep.mirror":
            return shape_result(brep.mirror(brep.load(a["shape"]), a["plane"], a["at"], a["keep"]), a["out"])
        if cmd == "brep.boolean":
            return shape_result(brep.boolean(brep.load(a["a"]), brep.load(a["b"]), a["op"]), a["out"])
        if cmd == "brep.fillet":
            return shape_result(brep.fillet(brep.load(a["shape"]), a["r"], a.get("faces"), a.get("chamfer", False)), a["out"])
        if cmd == "brep.allowance":
            return shape_result(brep.allowance(brep.load(a["shape"]), a["faces"], a["t"]), a["out"])
        if cmd == "brep.rebuild":
            from . import rebuild
            shape, stats = rebuild.rebuild(a)
            return {**shape_result(shape, a["out"], 0.03, True), **stats}
        if cmd == "brep.export_step":
            return {"path": brep.export_step(brep.load(a["shape"]), a["path"])}
        if cmd == "fea.static":
            return fea.static(a)
        if cmd == "fea.modal":
            return fea.modal(a)
        if cmd == "assembly.solve":
            from . import assembly
            return assembly.solve(a)
        if cmd == "fea.read_results":
            return fea.read_results(a)
        if cmd == "proc.simulate":
            from . import process
            return process.simulate(a)
        if cmd == "proc.heat":
            from . import process
            return process.heat(a)
        if cmd == "cfd.study":
            from . import flow
            return flow.study(a)
        if cmd.startswith("network."):
            from . import network
            return {"network.analyze": network.analyze, "network.optimize": network.optimize}[cmd](a)
        if cmd == "fluidopt.optimize":
            from . import fluidopt
            return fluidopt.optimize(a)
        if cmd == "cfd.info":
            from . import foam
            return foam.info(a)
        if cmd == "cfd.openfoam":
            from . import foam
            return foam.study(a)
        if cmd.startswith("physics."):
            from . import physics
            return {"physics.harmonic": physics.harmonic, "physics.random": physics.random_vibration, "physics.buckling": physics.buckling,
                    "physics.thermal": physics.thermal, "physics.thermomechanical": physics.thermomechanical}[cmd](a)
        if cmd.startswith("study."):
            from . import study
            return {"study.static": study.static, "study.modal": study.modal, "study.mesh": study.mesh_preview,
                    "study.section": study.section}[cmd](a)
        if cmd.startswith("topo."):
            from . import topo
            return {"topo.optimize": topo.optimize}[cmd](a)
        if cmd.startswith("lattice."):
            from . import homog
            return {"lattice.homogenize": homog.homogenize}[cmd](a)
        if cmd == "rhino.brep":
            from .ingenieria import servicio
            r = servicio.grasshopper({**a, "salidas": [a["salida"], *a.get("extra", [])]})
            x = r["salidas"][a["salida"]]
            if not x.get("step"):
                raise ValueError(f"La salida «{a['salida']}» de Grasshopper no ha dado ningún sólido")
            return {**shape_result(brep.import_step(x["step"]), a["out"]), "gh": r}
        if cmd == "encargo.brep":
            from .ingenieria import servicio
            r = servicio.generar(a)
            return {**shape_result(brep.load(os.path.join(r["carpeta"], r["ficheros"]["brep"])), a["out"], freeform=bool(r["nudos"])), "resultado": r}
        if cmd.startswith(("encargo.", "rhino.")):
            from .ingenieria import servicio
            if cmd in servicio.ORDENES:
                return servicio.ORDENES[cmd](a)
        raise ValueError(f"Orden desconocida: {cmd}")

    out.write(json.dumps({"id": 0, "ok": True, "result": {"ready": True}}) + "\n")
    for line in sys.stdin:
        line = line.strip()
        if not line:
            continue
        req = json.loads(line)
        t0 = time.time()
        trace.reset()
        progress.bind(out, req.get("id"))
        try:
            res = {"id": req.get("id"), "ok": True, "result": run(req["cmd"], req.get("args", {}))}
        except Exception as e:  # report, keep serving
            traceback.print_exc(file=sys.stderr)
            res = {"id": req.get("id"), "ok": False, "error": str(e) or e.__class__.__name__}
        res["ms"] = round((time.time() - t0) * 1000)
        res["trace"] = trace.take()
        out.write(json.dumps(res) + "\n")


if __name__ == "__main__":
    main()
