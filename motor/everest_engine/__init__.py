"""EVEREST compute engine: exact B-rep (OpenCascade through build123d/OCP), meshing (gmsh) and FEA (scikit-fem).

Runs as a child process of Everest.exe and talks newline-delimited JSON on stdin/stdout:
request {"id": 1, "cmd": "...", "args": {...}} -> response {"id": 1, "ok": true, "result": {...}}.
Shapes, meshes and fields travel as files in a cache folder; only paths and small numbers go through the pipe.
"""
