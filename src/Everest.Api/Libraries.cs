using System;
using System.Collections.Generic;
using System.Text.Json;
using Everest.Core;
using Everest.Geometry;
using PicoGK;

namespace Everest.Api;

public static class Libraries
{
	private static IReadOnlyDictionary<string, string>? _engineVersions;

	public static IReadOnlyList<LibraryInfo> All()
	{
		IReadOnlyDictionary<string, string> v = _engineVersions ?? new Dictionary<string, string>();
		LibraryInfo[] array = new LibraryInfo[18]
		{
			new LibraryInfo("PicoGK", "PicoGK (sobre OpenVDB)", typeof(Voxels).Assembly.GetName().Version?.ToString(3), "Apache-2.0 (PicoGK) · MPL-2.0 (OpenVDB)", "Servidor EVEREST, código nativo C++", "Núcleo de vóxeles: booleanas, offsets, redondeos, voxelizar mallas, barras y campos implícitos, extraer la malla de superficie y leer cortes de distancias.", "CPU. Algunas operaciones de OpenVDB usan varios núcleos (TBB); el resto, uno."),
			new LibraryInfo("EVEREST", "EVEREST (C# / .NET " + Environment.Version.ToString(2) + ")", typeof(Trace).Assembly.GetName().Version?.ToString(3), "Propio", "Servidor EVEREST", "Algoritmos propios: campos de lattices, isogrids y TPMS, manifolds, orientación, soportes, corte y rayado, mallas para el visor, organización del grafo y la caché.", $"CPU, en paralelo en los {Environment.ProcessorCount} hilos donde se indica."),
			new LibraryInfo("Puente Python", "Puente con el motor Python", null, "Propio", "Servidor EVEREST ↔ proceso Python", "Envía cada orden al motor Python y recibe el resultado. Su tiempo es la comunicación y la espera.", "—"),
			new LibraryInfo("Python", "Motor de cálculo Python", "everest-engine", "Propio", "Proceso aparte (uv)", "Arranque del motor: la primera orden de la sesión carga OpenCascade, gmsh y SciPy.", "CPU"),
			null,
			null,
			null,
			null,
			null,
			null,
			null,
			null,
			null,
			null,
			null,
			null,
			null,
			null
		};
		string text = V("build123d");
		array[4] = new LibraryInfo("OpenCascade (build123d)", "OpenCascade vía build123d / OCP", (text != null) ? ("build123d " + text + " · OCP " + V("cadquery-ocp")) : null, "LGPL-2.1 con excepción (OpenCascade) · Apache-2.0 (build123d)", "Motor Python", "Geometría exacta B-rep: importar y exportar STEP, primitivas, booleanas, redondeos, chaflanes, demasías, transformar y teselar.", "CPU, un núcleo");
		array[5] = new LibraryInfo("gmsh", "gmsh", V("gmsh"), "GPL-2.0+ con excepción de enlace", "Motor Python", "Malla de tetraedros cuadráticos de las piezas exactas para el cálculo por elementos finitos.", "CPU");
		array[6] = new LibraryInfo("scikit-fem", "scikit-fem", V("scikit-fem"), "BSD-3", "Motor Python", "Elementos finitos: ensamblado de rigidez y masa, cargas, tensiones.", "CPU, un núcleo");
		array[7] = new LibraryInfo("SciPy · SuperLU", "SciPy — SuperLU", V("scipy"), "BSD-3", "Motor Python", "Resolver sistemas pequeños y medianos de forma directa (factorización).", "CPU, un núcleo");
		array[8] = new LibraryInfo("SciPy · ARPACK + SuperLU", "SciPy — ARPACK", V("scipy"), "BSD-3", "Motor Python", "Frecuencias y modos propios (análisis modal).", "CPU, un núcleo");
		array[9] = new LibraryInfo("SciPy · sparse", "SciPy — matrices dispersas", V("scipy"), "BSD-3", "Motor Python", "Ensamblado de la simulación de proceso.", "CPU, un núcleo");
		array[10] = new LibraryInfo("SciPy · ndimage", "SciPy — ndimage", V("scipy"), "BSD-3", "Motor Python", "Filtro del índice de acumulación de calor.", "CPU, un núcleo");
		array[11] = new LibraryInfo("SciPy · KD-tree", "SciPy — KD-tree", V("scipy"), "BSD-3", "Motor Python", "Encontrar las caras de la malla de cálculo con apoyos y cargas.", "CPU, un núcleo");
		string text2 = V("pypardiso");
		array[12] = new LibraryInfo("PARDISO (Intel MKL)", "PARDISO de Intel MKL (vía pypardiso)", (text2 != null) ? ("pypardiso " + text2 + " · MKL " + V("mkl")) : null, "Licencia simplificada de Intel (gratuita, redistribuible) · BSD-3 (pypardiso)", "Motor Python", "Solver directo de los sistemas de la simulación estática, modal y de proceso. Si no está instalado, se usan SuperLU y PyAMG.", "CPU, todos los núcleos");
		array[13] = new LibraryInfo("PyAMG", "PyAMG", V("pyamg"), "MIT", "Motor Python", "Resolver sistemas grandes de forma iterativa (multimalla + gradiente conjugado).", "CPU, un núcleo");
		array[14] = new LibraryInfo("NumPy (código EVEREST en Python)", "NumPy", V("numpy"), "BSD-3", "Motor Python", "Código propio del motor escrito con NumPy: rejillas, tensiones residuales, campos, ficheros de resultados.", "CPU, un núcleo");
		array[15] = new LibraryInfo("meshio", "meshio", V("meshio"), "MIT", "Motor Python", "Leer y escribir resultados (VTU, VTK, INP, BDF…).", "CPU");
		array[16] = new LibraryInfo("three.js", "three.js", "0.170", "MIT", "Navegador", "Visor 3D: dibuja las mallas, colores de campos, capas y selección de caras.", "GPU (WebGL)");
		array[17] = new LibraryInfo("React Flow", "React Flow (@xyflow/react)", "12", "MIT", "Navegador", "Editor de nodos.", "CPU del navegador");
		return Lista.De<LibraryInfo>(array);
		string? V(string k)
		{
			if (!v.TryGetValue(k, out string value))
			{
				return null;
			}
			return value;
		}
	}

	public static void RefreshEngineVersions()
	{
		bool flag = _engineVersions != null;
		if (!flag)
		{
			string state = Engine.Shared.State;
			bool flag2 = ((state == "listo" || state == "calculando") ? true : false);
			flag = !flag2;
		}
		if (flag)
		{
			return;
		}
		try
		{
			JsonElement jsonElement = Engine.Shared.Call("ping");
			Dictionary<string, string> dictionary = new Dictionary<string, string>();
			if (jsonElement.TryGetProperty("versions", out var value))
			{
				foreach (JsonProperty item in value.EnumerateObject())
				{
					dictionary[item.Name] = item.Value.GetString() ?? "";
				}
			}
			dictionary["python"] = jsonElement.GetProperty("python").GetString() ?? "";
			_engineVersions = dictionary;
		}
		catch
		{
		}
	}
}
