using System.Collections.Generic;

namespace Everest.Geometry;

/// <summary>
/// What each node does and what each field means, with an example, in one place. The catalog (palette, inspector and
/// Sherpa) uses these texts; a node's own Description/Help are the fallback.
/// </summary>
public static class NodeDocs
{
	private const string PosX = "Posición en X del punto de referencia, en mm. Ejemplo: 0 deja la pieza centrada en el origen";

	private const string PosY = "Posición en Y, en mm";

	private const string PosZ = "Altura de la base, en mm. En impresión, Z es la dirección de construcción: Z = 0 es la placa";

	private const string Mapping = "Cómo se extiende el patrón sobre la superficie. Plana: proyección perpendicular (paneles, tapas). Cilíndrica: se desenrolla alrededor de un eje (virolas, tubos, conos); la celda se ajusta para cerrar la vuelta sin costura";

	private const string Axis = "Dirección de proyección (plana) o eje del cilindro (cilíndrica). «Normal media» usa la orientación media de las caras elegidas";

	private const string Center = "Punto por el que pasa el eje del cilindro, o centro para los fades radiales, en mm";

	private const string Fade = "Hace variar el valor a lo largo de la superficie: a lo largo de u (primera dirección del desarrollo), de v, radialmente desde el centro, con la profundidad o según un campo de resultados (por ejemplo la tensión de un estático)";

	private const string FadeA = "Dónde empieza el fade: posición en mm (u, v, radial, profundidad) o valor del campo (por ejemplo 5 MPa)";

	private const string FadeB = "Dónde termina el fade. Fuera del intervalo se mantiene el valor del extremo";

	private const string FieldName = "Nombre del campo que gobierna el fade «según un campo»: von_mises, energia_deformacion o desplazamiento (estático), modo_1_amplitud (modal) o el de un fichero importado";

	private static readonly Dictionary<string, (string desc, Dictionary<string, string> help)> Docs = new Dictionary<string, (string, Dictionary<string, string>)>
	{
		["geo.box"] = ("Prisma rectangular, centrado en (x, y) y con la base en z. Punto de partida para bloques, placas y espacios de diseño. Ejemplo: 100 × 60 × 50 como espacio de diseño de un manifold.", new Dictionary<string, string>
		{
			["sx"] = "Largo en X, en mm",
			["sy"] = "Ancho en Y, en mm",
			["sz"] = "Alto en Z, en mm",
			["x"] = "Posición en X del punto de referencia, en mm. Ejemplo: 0 deja la pieza centrada en el origen",
			["y"] = "Posición en Y, en mm",
			["z"] = "Altura de la base, en mm. En impresión, Z es la dirección de construcción: Z = 0 es la placa"
		}),
		["geo.cylinder"] = ("Cilindro macizo a lo largo de Z, con la base en (x, y, z). Ejemplo: Ø18 × 50 como paso de tornillo que un manifold debe esquivar.", new Dictionary<string, string>
		{
			["d"] = "Diámetro, en mm",
			["h"] = "Altura a lo largo de Z, en mm",
			["x"] = "Posición en X del punto de referencia, en mm. Ejemplo: 0 deja la pieza centrada en el origen",
			["y"] = "Posición en Y, en mm",
			["z"] = "Altura de la base, en mm. En impresión, Z es la dirección de construcción: Z = 0 es la placa"
		}),
		["geo.tube"] = ("Tubo a lo largo de Z: diámetro exterior y pared. Ejemplo: Ø20, pared 1 mm, 40 de alto.", new Dictionary<string, string>
		{
			["d"] = "Diámetro exterior, en mm",
			["wall"] = "Espesor de pared, en mm. Debe ser menor que el radio",
			["h"] = "Altura, en mm",
			["x"] = "Posición en X del punto de referencia, en mm. Ejemplo: 0 deja la pieza centrada en el origen",
			["y"] = "Posición en Y, en mm",
			["z"] = "Altura de la base, en mm. En impresión, Z es la dirección de construcción: Z = 0 es la placa"
		}),
		["geo.sphere"] = ("Esfera centrada en (x, y, z).", new Dictionary<string, string>
		{
			["d"] = "Diámetro, en mm",
			["x"] = "Posición en X del punto de referencia, en mm. Ejemplo: 0 deja la pieza centrada en el origen",
			["y"] = "Posición en Y, en mm",
			["z"] = "Altura del centro, en mm"
		}),
		["geo.union"] = ("Une dos piezas en un solo sólido. Ejemplo: brida + tubo.", new Dictionary<string, string>()),
		["geo.subtract"] = ("Quita de la pieza lo que conectes en la segunda entrada. Ejemplo: bloque menos el fluido de un manifold para dejar los canales huecos.", new Dictionary<string, string>()),
		["geo.intersect"] = ("Deja solo lo que las dos piezas tienen en común. Ejemplo: un lattice infinito recortado a la forma de la pieza.", new Dictionary<string, string>()),
		["geo.shell"] = ("Vacía el sólido dejando una pared hacia dentro; el hueco queda cerrado (sin salida de polvo). Ejemplo: pared de 1,5 mm en un soporte para aligerarlo antes de rellenarlo con lattice.", new Dictionary<string, string> { ["t"] = "Espesor de la pared que queda, en mm" }),
		["geo.offset"] = ("Desplaza toda la superficie hacia fuera (positivo) o hacia dentro (negativo). Ejemplo: +0,5 mm de sobreespesor general en una pieza de vóxel.", new Dictionary<string, string> { ["dist"] = "Distancia en mm. Positivo engorda, negativo adelgaza" }),
		["geo.fillet"] = ("Redondea las aristas cóncavas y convexas de un sólido de vóxel. Con el motor exacto además puedes elegir las caras.", new Dictionary<string, string> { ["r"] = "Radio aproximado del redondeo, en mm" }),
		["geo.import_mesh"] = ("Lee una malla cerrada (STL binario o ASCII, 3MF) y la convierte en sólido de vóxel. Si el fichero cambia, se recalcula solo. Para un STEP usa «STEP exacto», que no lo convierte a malla.", new Dictionary<string, string>
		{
			["path"] = "Ruta completa del fichero. Lo más cómodo es «Importar archivo» o arrastrarlo al lienzo",
			["scale"] = "Factor de escala. Ejemplo: 25,4 si el STL está en pulgadas, 1000 si está en metros"
		}),
		["geo.transform"] = ("Mueve, gira (X, luego Y, luego Z) y escala el sólido. Ejemplo: girar 45° en X para orientar una pieza en la placa y reducir voladizos.", new Dictionary<string, string>
		{
			["dx"] = "Desplazamiento en X, mm",
			["dy"] = "Desplazamiento en Y, mm",
			["dz"] = "Desplazamiento en Z, mm",
			["rx"] = "Giro alrededor de X, en grados",
			["ry"] = "Giro alrededor de Y, en grados",
			["rz"] = "Giro alrededor de Z, en grados",
			["scale"] = "Escala uniforme. 1 = igual",
			["pivot"] = "Punto respecto al que se gira y escala: el origen o el centro de la pieza"
		}),
		["geo.mirror"] = ("Refleja el sólido respecto a un plano, y puede conservar el original y unir ambos. Ejemplo: modelar media pieza y completarla por simetría.", new Dictionary<string, string>
		{
			["plane"] = "Plano de simetría",
			["at"] = "Posición del plano a lo largo de su normal, en mm",
			["keep"] = "Sí: une original y copia. No: solo la copia"
		}),
		["geo.pattern_linear"] = ("Repite el sólido N veces con un paso fijo y une las copias. Ejemplo: 5 aletas cada 8 mm en X.", new Dictionary<string, string>
		{
			["count"] = "Número total de piezas, incluida la original",
			["dx"] = "Paso entre copias en X, mm",
			["dy"] = "Paso en Y, mm",
			["dz"] = "Paso en Z, mm"
		}),
		["geo.pattern_polar"] = ("Repite el sólido girando alrededor de un eje. Ejemplo: 6 taladros a 360° alrededor de Z.", new Dictionary<string, string>
		{
			["count"] = "Número total de piezas, incluida la original",
			["angle"] = "Ángulo total. Con 360° las copias se reparten en la vuelta sin repetir la primera",
			["axis"] = "Eje de giro",
			["cx"] = "Punto por el que pasa el eje del cilindro, o centro para los fades radiales, en mm",
			["cy"] = "Punto por el que pasa el eje del cilindro, o centro para los fades radiales, en mm",
			["cz"] = "Punto por el que pasa el eje del cilindro, o centro para los fades radiales, en mm"
		}),
		["geo.tpms"] = ("Rellena el sólido con una superficie mínima periódica (TPMS) de espesor dado. Para cambiar de tipo o de espesor según la posición o una simulación, usa «Lattice graduado». Ejemplo: gyroid de celda 8 mm y lámina 0,8 mm.", new Dictionary<string, string>
		{
			["type"] = "Gyroid: isótropo y autoportante (el más usado en LPBF). Schwarz P: celdas más cerradas. Diamante: el más rígido a igual masa. Neovius: más superficie (intercambio de calor)",
			["cell"] = "Periodo de la celda, en mm",
			["t0"] = "Espesor de lámina abajo (Z mínima), mm",
			["t1"] = "Espesor arriba (Z máxima), mm. Igual que abajo = espesor constante"
		}),
		["geo.strut_lattice"] = ("Rellena el sólido con una red de barras. Ejemplo: octet de celda 6 mm y barras de 0,8 mm para un núcleo ligero y rígido.", new Dictionary<string, string>
		{
			["type"] = "Cúbica: barras en los ejes (rígida en esas direcciones). BCC: diagonales al centro (blanda, buena absorción). FCC y octet: más rígidas y casi isótropas",
			["cell"] = "Tamaño de la celda, mm",
			["d"] = "Diámetro de las barras, mm. En LPBF, por debajo de ~0,4 mm no es fiable"
		}),
		["geo.infill"] = ("Aligera dejando una piel exterior y rellenando el interior con un TPMS. Ejemplo: piel 1,5 mm y gyroid 0,8 mm de celda 8.", new Dictionary<string, string>
		{
			["skin"] = "Espesor de la piel maciza exterior, mm",
			["type"] = "Tipo de TPMS del relleno",
			["cell"] = "Celda del relleno, mm",
			["t"] = "Espesor de lámina del relleno, mm"
		}),
		["lat.graded"] = ("Rellena la pieza con un TPMS cuyo espesor de pared (en mm reales) y tamaño de celda cambian de un sitio a otro, siguiendo un eje, la distancia a un punto o un campo de simulación; puede pasar de un tipo a otro en una banda donde las dos láminas se solapan, así que la transición no se rompe. Comprueba piezas sueltas, paredes bajo el mínimo, polvo atrapado y voladizo (salida «Avisos», en rojo), y da el lattice como material equivalente para estudiarlo rápido. Ejemplo: gyroid abajo y diamante arriba con transición de 20 a 30 mm, celda de 6 a 10 mm a lo alto.", new Dictionary<string, string>
		{
			["type_a"] = "Tipo de TPMS al principio de la transición",
			["type_b"] = "Tipo al final. Igual que el A para no cambiar de tipo",
			["blend"] = "Qué gobierna el cambio de tipo: un eje, la distancia radial a un punto o un campo",
			["blend_a"] = "Dónde empieza la transición (mm o valor del campo)",
			["blend_b"] = "Dónde termina. Si la banda es más estrecha que una celda se ensancha sola",
			["thick"] = "Qué gobierna el espesor de pared",
			["t0"] = "Espesor de pared al principio, mm reales (lo que mide un calibre)",
			["t1"] = "Espesor de pared al final, mm",
			["thick_a"] = "Dónde empieza a variar el espesor",
			["thick_b"] = "Dónde termina de variar",
			["cell_by"] = "Qué gobierna el tamaño de celda. «Fijo» = siempre igual",
			["cell"] = "Tamaño de celda al principio, mm",
			["cell1"] = "Tamaño de celda al final, mm. Las celdas se estiran de forma continua, sin costuras",
			["cell_a"] = "Dónde empieza a variar la celda",
			["cell_b"] = "Dónde termina",
			["invert_cell"] = "Con un campo: celdas pequeñas donde el campo es bajo en vez de alto",
			["min_wall"] = "Pared mínima que la máquina construye bien, mm. Ninguna pared queda por debajo, tampoco en la transición",
			["skin"] = "Piel exterior maciza alrededor del lattice, mm. 0 = sin piel (si hay piel, el polvo queda atrapado: lo avisa)",
			["field_name"] = "Nombre del campo que gobierna el fade «según un campo»: von_mises, energia_deformacion o desplazamiento (estático), modo_1_amplitud (modal) o el de un fichero importado",
			["checks"] = "Comprobar piezas sueltas, paredes finas, polvo atrapado y voladizo",
			["drop_loose"] = "Quitar las islas sueltas que quedan al recortar con la pieza (en la máquina flotarían)",
			["cx"] = "Punto por el que pasa el eje del cilindro, o centro para los fades radiales, en mm",
			["cy"] = "Punto por el que pasa el eje del cilindro, o centro para los fades radiales, en mm",
			["cz"] = "Punto por el que pasa el eje del cilindro, o centro para los fades radiales, en mm"
		}),
		["lat.homogenize"] = ("Calcula la rigidez equivalente de un tipo de celda por homogeneización periódica (seis deformaciones unitarias sobre una celda de vóxeles) y la ajusta a E*/E = C·ρⁿ. Sirve para comprobar o rehacer la tabla que usan el lattice graduado y los estudios con material equivalente.", new Dictionary<string, string>
		{
			["type"] = "Tipo de celda",
			["n"] = "Vóxeles por lado de la celda: más es más preciso y más lento",
			["nu"] = "Coeficiente de Poisson del material macizo"
		}),
		["sim.study"] = ("Estudio de simulación sobre la pieza. Tipos: estática, frecuencias, respuesta armónica, vibración aleatoria (PSD), pandeo lineal, térmica estacionaria y transitoria, termomecánica, y CFD laminar, turbulento (OpenFOAM k-ω SST) o con calor conjugado. Pones las condiciones haciendo clic en las caras del visor y se dibujan sobre la pieza (flechas, conos, temperaturas, entradas y salidas). En CFD la pieza es el volumen de fluido. Muestra la ficha del solver, la malla y la convergencia. Solo calcula al pulsar «Resolver» (o en automático). Su salida «Estudio» alimenta las optimizaciones y la validación final.", new Dictionary<string, string>
		{
			["h"] = "Tamaño de elemento (o de celda en CFD), mm. 0 = automático",
			["E"] = "Módulo de Young, MPa. 0 = el del material del proyecto",
			["nu"] = "Coeficiente de Poisson. 0 = el del material",
			["yield"] = "Límite elástico, MPa, para el coeficiente de seguridad",
			["rho"] = "Densidad, g/cm³ (peso propio, frecuencias, dinámica, transitoria)",
			["modes"] = "Modos: los que se muestran, los que entran en la superposición modal (dinámica) o los de pandeo",
			["convergence"] = "Repite con una malla 1,5 veces más fina y dice cuánto cambian los resultados",
			["auto"] = "Resolver solo cada vez que cambia algo, sin pulsar «Resolver»",
			["f_min"] = "Inicio del barrido, Hz",
			["f_max"] = "Final del barrido, Hz. Incluye modos hasta 1,5 veces esta frecuencia",
			["n_freq"] = "Puntos del barrido (además se refina junto a cada resonancia)",
			["damping"] = "Amortiguamiento modal, % del crítico",
			["psd"] = "Densidad espectral de aceleración de la base: pares «Hz g²/Hz» separados por «;». Ejemplo: 20 0.0044; 100 0.0044; 300 0.01; 700 0.01; 2000 0.0026",
			["k"] = "Conductividad, W/(m·K). 0 = la del material",
			["cp"] = "Calor específico, J/(kg·K). 0 = el del material",
			["alpha"] = "Dilatación térmica, ×10⁻⁶ /K. 0 = la del material",
			["t_ref"] = "Temperatura a la que la pieza no tiene tensiones térmicas, °C",
			["t_end"] = "Duración de la térmica transitoria, s",
			["steps"] = "Pasos de tiempo (Euler implícito)",
			["t0"] = "Temperatura inicial de toda la pieza, °C",
			["fluid"] = "Fluido del CFD (propiedades a temperatura ambiente)",
			["fl_rho"] = "Densidad del fluido, kg/m³. 0 = la del fluido elegido",
			["fl_mu"] = "Viscosidad dinámica, Pa·s. 0 = la del fluido elegido",
			["fl_cp"] = "Calor específico del fluido, J/(kg·K)",
			["fl_k"] = "Conductividad del fluido, W/(m·K)",
			["cfd_cells"] = "Con tamaño de celda 0, las celdas de fluido que se buscan",
			["cfd_iter"] = "Iteraciones: Picard en el solver de EVEREST (convergen en 5–15), SIMPLE en OpenFOAM (300–1000)",
			["cfd_engine"] = "Quién resuelve el CFD laminar: EVEREST (sin instalar nada) u OpenFOAM"
		}),
		["sim.validate"] = ("Repite un estudio sobre la pieza final (optimizada, aligerada o con lattice): las condiciones caen en las caras de la pieza nueva que están donde estaban las originales. Es la comprobación de que lo optimizado funciona.", new Dictionary<string, string>
		{
			["h"] = "Tamaño de elemento, mm. En lattices, menor que la mitad de la pared para captarla",
			["convergence"] = "Repite con una malla más fina y compara"
		}),
		["opt.fluid_topology"] = ("Optimización topológica de fluidos: dibuja los canales dentro de un espacio de diseño con las entradas, salidas y el calor de un estudio CFD hecho sobre él. Mínima pérdida de carga a un volumen de fluido, o placa fría: mínima temperatura de las caras calientes con un límite de pérdida de carga. Puede obligar a que los techos de los canales sean autoportantes en LPBF. Flujo laminar (Stokes con medio poroso): valida el resultado con un CFD.", new Dictionary<string, string>
		{
			["objective"] = "Qué se busca",
			["volume"] = "Fracción del espacio de diseño que puede ser fluido, %",
			["pressure_limit"] = "Pérdida de carga máxima en placa fría, Pa. 0 = el doble de la del punto de partida",
			["min_member"] = "Espesor mínimo de canal y de pared, mm",
			["overhang"] = "Techos de canal a 45° o más respecto a la placa",
			["build"] = "Dirección de construcción",
			["symmetry"] = "Planos de simetría",
			["iterations"] = "Iteraciones (cada una resuelve el flujo)",
			["cells"] = "Celdas de la rejilla",
			["threshold"] = "Densidad a la que se corta el canal liso"
		}),
		["opt.topology"] = ("Optimización topológica: quita material del espacio de diseño donde no trabaja, con los apoyos, cargas y casos de carga de un estudio. Objetivos: máxima rigidez a un volumen dado (con límites opcionales) o mínima masa con un límite de tensión y/o de desplazamiento. Puede obligar a que el resultado sea autoportante en LPBF (45° respecto a la dirección de construcción), simétrico y respetar zonas a conservar o prohibidas; las caras del estudio se conservan solas. Mientras calcula, el visor enseña la densidad en vivo. Conecta su salida a una «Validación final».", new Dictionary<string, string>
		{
			["objective"] = "Máxima rigidez a un volumen, o mínima masa con límites",
			["volume"] = "Porcentaje del espacio de diseño que queda (máxima rigidez). Ejemplo: 25 %",
			["stress_limit"] = "Tensión de Von Mises máxima, MPa. 0 al minimizar masa = límite elástico / coeficiente de seguridad",
			["safety"] = "Coeficiente de seguridad sobre el límite elástico",
			["displacement_limit"] = "Desplazamiento medio de las caras cargadas en la dirección de la carga, mm. 0 = sin límite",
			["min_member"] = "Espesor mínimo de las barras, mm (radio del filtro). 0 = tres celdas",
			["overhang"] = "Que todo se apoye en lo de debajo a 45° o más: sale sin soportes internos",
			["build"] = "Dirección de construcción en la máquina",
			["symmetry"] = "Planos de simetría por el centro del espacio de diseño",
			["iterations"] = "Iteraciones máximas. 60–100 suele bastar",
			["cells"] = "Celdas de la rejilla de cálculo: más detalle y más tiempo",
			["threshold"] = "Densidad a la que se corta la pieza lisa. Si cortar ahí rompería un camino de carga se baja sola"
		}),
		["ana.overhang"] = ("Mide la superficie que mira hacia abajo con menos inclinación que el ángulo crítico: en LPBF necesita soporte. No cuenta lo apoyado en la placa. En el visor sale en rojo.", new Dictionary<string, string> { ["angle"] = "Ángulo crítico medido desde la placa. 45° es lo habitual en LPBF; con parámetros ajustados se baja a 30–35°" }),
		["ana.thin_walls"] = ("Encuentra zonas más finas que el espesor mínimo que la máquina construye bien. En el visor salen en rojo sobre la pieza.", new Dictionary<string, string> { ["tmin"] = "Espesor mínimo fiable, mm. Ejemplo: 0,4–0,6 en LPBF de titanio" }),
		["sel.surface"] = ("Elige caras de una pieza para usarlas en isogrids, lattices conformes, cortes, límites, sobreespesores o cargas de una simulación. Con el nodo seleccionado, pasa el ratón por la pieza del visor (se resalta lo que se elegiría) y haz clic para añadir o quitar. En un STEP se elige la cara exacta; en vóxel, la zona lisa alrededor del punto.", new Dictionary<string, string>
		{
			["mode"] = "Cómo se eligen: con clics en el visor, por orientación (todas las caras que miran a una dirección), por número de cara del STEP o toda la superficie",
			["tol"] = "Solo en vóxel: cuánto puede girar la superficie entre triángulos vecinos sin cortar la zona. 15° separa caras a 90° y sigue superficies curvas",
			["dx"] = "Componente X de la dirección (modo por orientación). Ejemplo: 0, 0, 1 elige lo que mira hacia arriba",
			["dy"] = "Componente Y de la dirección",
			["dz"] = "Componente Z de la dirección",
			["cone"] = "Desviación máxima respecto a la dirección. 10° = solo caras casi paralelas; 180° = todo"
		}),
		["sel.thicken"] = ("Convierte las caras elegidas en un sólido de espesor dado. Sirve como herramienta de corte, zona prohibida o refuerzo. Ejemplo: engrosar 3 mm la cara de asiento de una junta y restarla para dejar sitio a la tapa.", new Dictionary<string, string>
		{
			["t"] = "Espesor, mm",
			["side"] = "Hacia fuera de la pieza, hacia dentro o centrado en la superficie"
		}),
		["sel.cut"] = ("Corta el sólido por las caras elegidas, prolongadas más allá de su borde, y conserva un lado. También sirve como límite de diseño. Ejemplo: recortar un lattice por la cara superior de la pieza original.", new Dictionary<string, string> { ["keep"] = "Qué lado se conserva respecto a la normal de las caras" }),
		["lat.isogrid"] = ("Nervios sobre las caras elegidas: rebaja cajeras dejando los nervios (aligerar un panel) o añade nervios hacia fuera (rigidizar). Patrón, celda y ancho configurables, con fades. Ejemplo: isogrid de 14 mm, nervio de 1,4 mm, 3 mm de cajera, marco de 2,5 mm en el borde.", new Dictionary<string, string>
		{
			["pattern"] = "Isogrid: triángulos equiláteros (rígido e isótropo en el plano). Orthogrid: cuadrícula. Anisogrid: rombos helicoidales (virolas). Panal hexagonal. Kagome: triángulos y hexágonos",
			["mode"] = "Rebajar: la cara baja la profundidad indicada salvo en los nervios. Añadir: los nervios crecen hacia fuera",
			["cell"] = "Tamaño de la celda (lado del triángulo, del cuadrado o del hexágono), mm",
			["w"] = "Ancho del nervio, mm. En LPBF, ≥ 0,8 mm es fiable",
			["h"] = "Altura del nervio o profundidad de la cajera, mm",
			["node_r"] = "Refuerzo circular donde se cruzan los nervios (isogrid y orthogrid), mm. 0 = sin nudos",
			["frame"] = "Nervio perimetral junto al borde de la selección, mm. Evita que las cajeras salgan por el canto. 0 = sin marco",
			["helix"] = "Ángulo de las dos familias de nervios del anisogrid respecto a la dirección u",
			["rot"] = "Gira el patrón sobre la superficie, en grados",
			["mapping"] = "Cómo se extiende el patrón sobre la superficie. Plana: proyección perpendicular (paneles, tapas). Cilíndrica: se desenrolla alrededor de un eje (virolas, tubos, conos); la celda se ajusta para cerrar la vuelta sin costura",
			["axis"] = "Dirección de proyección (plana) o eje del cilindro (cilíndrica). «Normal media» usa la orientación media de las caras elegidas",
			["cx"] = "Punto por el que pasa el eje del cilindro, o centro para los fades radiales, en mm",
			["cy"] = "Punto por el que pasa el eje del cilindro, o centro para los fades radiales, en mm",
			["cz"] = "Punto por el que pasa el eje del cilindro, o centro para los fades radiales, en mm",
			["fade"] = "Hace variar el valor a lo largo de la superficie: a lo largo de u (primera dirección del desarrollo), de v, radialmente desde el centro, con la profundidad o según un campo de resultados (por ejemplo la tensión de un estático)",
			["fade_a"] = "Dónde empieza el fade: posición en mm (u, v, radial, profundidad) o valor del campo (por ejemplo 5 MPa)",
			["fade_b"] = "Dónde termina el fade. Fuera del intervalo se mantiene el valor del extremo",
			["w1"] = "Ancho del nervio al final del fade, mm. Ejemplo: 1,4 → 0,9 hacia el exterior",
			["cell1"] = "Celda al final del fade (solo a lo largo de u o v; los nervios siguen siendo continuos)",
			["field_name"] = "Nombre del campo que gobierna el fade «según un campo»: von_mises, energia_deformacion o desplazamiento (estático), modo_1_amplitud (modal) o el de un fichero importado"
		}),
		["lat.conformal"] = ("Sustituye una capa bajo las caras elegidas por un TPMS que sigue la superficie (u, v y profundidad): sándwich con piel exterior y núcleo macizo o hueco. Con un campo de resultados conectado, el espesor puede seguir la tensión. Ejemplo: virola con capa de 4 mm, piel de 0,8 mm y gyroid de 6 mm.", new Dictionary<string, string>
		{
			["type"] = "Tipo de TPMS de la capa",
			["depth"] = "Espesor de la capa medido desde las caras elegidas hacia dentro, mm",
			["skin"] = "Piel maciza que queda en la superficie, mm",
			["core"] = "Qué queda por debajo de la capa: macizo, o hueco con una piel interior",
			["cell"] = "Celda a lo largo de la superficie, mm",
			["cell_w"] = "Celda en profundidad, mm",
			["t"] = "Espesor de la lámina del TPMS, mm",
			["t1"] = "Espesor al final del fade, mm",
			["fade"] = "Hace variar el valor a lo largo de la superficie: a lo largo de u (primera dirección del desarrollo), de v, radialmente desde el centro, con la profundidad o según un campo de resultados (por ejemplo la tensión de un estático)",
			["fade_a"] = "Dónde empieza el fade: posición en mm (u, v, radial, profundidad) o valor del campo (por ejemplo 5 MPa)",
			["fade_b"] = "Dónde termina el fade. Fuera del intervalo se mantiene el valor del extremo",
			["mapping"] = "Cómo se extiende el patrón sobre la superficie. Plana: proyección perpendicular (paneles, tapas). Cilíndrica: se desenrolla alrededor de un eje (virolas, tubos, conos); la celda se ajusta para cerrar la vuelta sin costura",
			["axis"] = "Dirección de proyección (plana) o eje del cilindro (cilíndrica). «Normal media» usa la orientación media de las caras elegidas",
			["cx"] = "Punto por el que pasa el eje del cilindro, o centro para los fades radiales, en mm",
			["cy"] = "Punto por el que pasa el eje del cilindro, o centro para los fades radiales, en mm",
			["cz"] = "Punto por el que pasa el eje del cilindro, o centro para los fades radiales, en mm",
			["field_name"] = "Nombre del campo que gobierna el fade «según un campo»: von_mises, energia_deformacion o desplazamiento (estático), modo_1_amplitud (modal) o el de un fichero importado"
		}),
		["fl.manifold"] = ("Enruta canales de una entrada a varias salidas dentro del espacio de diseño, evitando zonas prohibidas, con tronco común. Con un caudal calcula la pérdida de carga y el reparto entre salidas, y puede elegir los diámetros de cada tramo. La sección en gota o diamante apunta hacia +Z y se imprime sin soporte aunque el canal vaya tumbado. Da el cuerpo con canales y el fluido (réstalo de un bloque para tener el manifold macizo).", new Dictionary<string, string>
		{
			["inlet"] = "Punto de entrada x, y, z en mm. Ejemplo: -50, 0, 10. Puede estar en la cara del espacio de diseño",
			["outlets"] = "Salidas separadas por punto y coma. Ejemplo: 50, 18, 40; 50, -18, 40",
			["d"] = "Diámetro del canal, mm",
			["wall"] = "Pared alrededor del canal, mm",
			["section"] = "Gota y diamante: autoportantes en cualquier dirección. Redonda: solo autoportante en vertical o en diámetros pequeños; el rutado evita tumbarla",
			["angle"] = "Ángulo autoportante del techo del canal, desde la placa",
			["clearance"] = "Distancia extra a las zonas prohibidas, mm",
			["share"] = "0: cada salida por su camino. 1: las ramas aprovechan al máximo el tronco común",
			["cell"] = "Resolución de la búsqueda de caminos, mm. 0 = automática; menor = caminos más finos y más lento",
			["flow"] = "Caudal total de entrada, l/min. Con caudal, el nodo calcula la pérdida de carga y cómo se reparte el flujo entre salidas (fricción de Churchill, codos y derivaciones)",
			["fluid"] = "Fluido para el cálculo hidráulico",
			["optimize"] = "Elige los diámetros del tronco y de cada rama: mínima pérdida de carga manteniendo el reparto, o reparto igual",
			["d_min"] = "Diámetro mínimo que puede elegir la optimización, mm",
			["d_max"] = "Diámetro máximo, mm",
			["vol_max"] = "Volumen de fluido máximo frente al de todos los canales con el diámetro común, %",
			["split_tol"] = "Cuánto puede desviarse cada salida de su parte igual, %"
		}),
		["brep.import_step"] = ("Lee un STEP como sólido exacto (B-rep), sin convertirlo a malla: sus caras se eligen tal cual, admite operaciones exactas y se vuelve a exportar a STEP. Solo pasa a vóxel si entra en un lattice o una isogrid.", new Dictionary<string, string> { ["path"] = "Ruta del STEP. Lo más cómodo es «Importar archivo» o arrastrarlo al lienzo" }),
		["brep.box"] = ("Prisma rectangular, centrado en (x, y) y con la base en z. Punto de partida para bloques, placas y espacios de diseño.", new Dictionary<string, string>
		{
			["sx"] = "Largo en X, mm",
			["sy"] = "Ancho en Y, mm",
			["sz"] = "Alto en Z, mm",
			["x"] = "Posición en X del punto de referencia, en mm. Ejemplo: 0 deja la pieza centrada en el origen",
			["y"] = "Posición en Y, en mm",
			["z"] = "Altura de la base, en mm. En impresión, Z es la dirección de construcción: Z = 0 es la placa"
		}),
		["brep.cylinder"] = ("Cilindro macizo a lo largo de Z con la base en (x, y, z). Ejemplo: Ø10 × 100 para restar un taladro pasante.", new Dictionary<string, string>
		{
			["d"] = "Diámetro, mm",
			["h"] = "Altura, mm",
			["x"] = "Posición en X del punto de referencia, en mm. Ejemplo: 0 deja la pieza centrada en el origen",
			["y"] = "Posición en Y, en mm",
			["z"] = "Altura de la base, en mm. En impresión, Z es la dirección de construcción: Z = 0 es la placa"
		}),
		["brep.tube"] = ("Tubo a lo largo de Z: diámetro exterior y pared. Ejemplo: Ø20, pared 1 mm, 40 de alto.", new Dictionary<string, string>
		{
			["d"] = "Diámetro exterior, mm",
			["wall"] = "Espesor de pared, mm",
			["h"] = "Longitud, mm",
			["x"] = "Posición en X del punto de referencia, en mm. Ejemplo: 0 deja la pieza centrada en el origen",
			["y"] = "Posición en Y, en mm",
			["z"] = "Altura de la base, en mm. En impresión, Z es la dirección de construcción: Z = 0 es la placa"
		}),
		["brep.sphere"] = ("Esfera centrada en (x, y, z).", new Dictionary<string, string>
		{
			["d"] = "Diámetro, mm",
			["x"] = "Posición en X del punto de referencia, en mm. Ejemplo: 0 deja la pieza centrada en el origen",
			["y"] = "Posición en Y, en mm",
			["z"] = "Altura de la base, en mm. En impresión, Z es la dirección de construcción: Z = 0 es la placa"
		}),
		["brep.move"] = ("Mueve, gira (X, luego Y, luego Z) y escala el sólido, sin perder exactitud. Ejemplo: girar 45° en X para orientar una pieza en la placa.", new Dictionary<string, string>
		{
			["scale"] = "1 = tamaño real",
			["pivot"] = "Punto que no se mueve al girar o escalar"
		}),
		["brep.union"] = ("Une dos piezas en un solo sólido. Ejemplo: brida + tubo.", new Dictionary<string, string>()),
		["brep.subtract"] = ("Quita de la pieza lo que conectes en la segunda entrada. Ejemplo: taladros, alojamientos, cajeras de CAD.", new Dictionary<string, string>()),
		["brep.intersect"] = ("Deja solo lo que las dos piezas tienen en común.", new Dictionary<string, string>()),
		["brep.fillet"] = ("Redondea o achaflana las aristas de las caras elegidas (conecta un «Seleccionar superficie» hecho sobre este mismo sólido), o todas las aristas si no conectas caras.", new Dictionary<string, string>
		{
			["r"] = "Radio del redondeo o distancia del chaflán, mm. Si falla, prueba con un valor menor",
			["kind"] = "Redondeo o chaflán"
		}),
		["brep.rebuild"] = ("El paso de una forma calculada a una superficie de diseño. La malla de una optimización sale con escalones y no sirve para diseñar: este nodo busca la superficie más lisa que contiene la pieza sin separarse de ella más que la holgura, y la entrega como sólido exacto (B-rep) para exportar a STEP y seguir trabajando (taladros, unión con bridas). Más holgura da más suavidad y más masa; menos holgura, más fidelidad al cálculo. La mayoría de los parches se unen con curvatura continua (G2) y el resto en tangencia (G1). Conecta el espacio de diseño exacto para que las caras de apoyo y de montaje salgan exactas y nada se salga de él. PicoGK comprueba al final qué queda fuera. Después repite la «Validación final» sobre su salida.", new Dictionary<string, string>
		{
			["tolerance"] = "Cuánto puede separarse de la pieza la superficie nueva, mm. Ejemplos: 0,3 para ser fiel al cálculo; 0,5 equilibrado; 1–2 para formas muy limpias. Si es demasiado pequeña para el detalle que hay, el suavizado previo sube solo y se indica",
			["side"] = "Contener: siempre por fuera de la pieza de referencia (añade masa). Centrada: la mitad de la holgura a cada lado (conserva la masa)",
			["patch"] = "Lado de cada parche, mm. 0 = automático (unos 2800 parches). Más pequeño sigue mejor el detalle; más grande da un STEP más ligero",
			["smooth"] = "Quita los escalones de la rejilla antes de ajustar, conservando el volumen, mm. 0 = automático. La pieza así suavizada es la referencia que se contiene",
			["max_patches"] = "Tope de seguridad: con muchos miles de parches un CAD tarda en abrir el STEP"
		}),
		["brep.allowance"] = ("Añade material sobre las caras que se mecanizarán después y mantiene el resto (las caras vecinas se alargan hasta encontrarlas). Exacto. Ojo: si una cara elegida es tangente a otras (por ejemplo a un redondeo), OpenCascade desplaza también las tangentes para no romper la tangencia. Ejemplo: 1 mm en las caras de asiento y en los alojamientos de rodamiento.", new Dictionary<string, string> { ["t"] = "Sobreespesor, mm. Típico en LPBF: 0,5–1,5 mm según rugosidad y deformación esperada" }),
		["sim.static"] = ("Análisis estático lineal: tensiones y desplazamientos con material elástico. Fija unas caras y carga otras (fuerza total en N repartida, y/o presión en MPa). Da Von Mises, desplazamiento, energía de deformación y coeficiente de seguridad a fluencia con el material del proyecto. Sus resultados pueden gobernar lattices e isogrids, y su salida «Estudio» lleva los mismos apoyos y cargas a la optimización topológica y a la validación final.", new Dictionary<string, string>
		{
			["fx2"] = "Fuerza X de la segunda carga, N (entrada «Carga 2»)",
			["fy2"] = "Fuerza Y de la segunda carga, N",
			["fz2"] = "Fuerza Z de la segunda carga, N",
			["p2"] = "Presión de la segunda carga, MPa"
		}),
		["sim.assembly"] = ("Dos o tres piezas exactas que se tocan, unidas con tornillos. Encuentra solo las caras en contacto y los agujeros que coinciden: en cada uno pone un tornillo con su precarga. Las caras se pueden abrir y deslizar (rozamiento). Calcula en dos pasos, como al montarlo: primero aprieta, después carga. Da la fuerza en cada tornillo, cuánto del rozamiento se usa, qué parte de la junta se abre y las tensiones de cada pieza. Las piezas tienen que estar colocadas en su sitio. Ejemplo: brida de cámara con 8 M6 a 9000 N y presión interior. Material elástico; no calcula hilos de rosca ni arandelas, ni el contacto del tornillo con la pared del agujero.", new Dictionary<string, string>
		{
			["bolts"] = "Con tuerca: atraviesa todas las piezas. Roscado: la rosca está en la última pieza conectada. Sin tornillos: solo contacto",
			["size"] = "Automático: la mayor métrica que cabe en el agujero (ISO 273, serie media)",
			["grade"] = "Clase de resistencia del tornillo: su límite elástico",
			["preload"] = "N en cada tornillo al apretar. 0 = el 70 % del límite elástico, que es lo habitual",
			["contact"] = "Pegado: las caras no se separan ni deslizan. Sin rozamiento: se separan y deslizan libremente",
			["mu"] = "Coeficiente de rozamiento entre las piezas. Metal mecanizado seco: 0,12–0,20; engrasado: 0,08–0,12",
			["fx"] = "N, repartida en las caras cargadas",
			["fy"] = "N",
			["fz"] = "N",
			["p"] = "MPa, hacia dentro de la pieza",
			["mat3"] = "Solo si hay pieza 3",
			["close"] = "mm. Las caras a menos de esta distancia se consideran en contacto desde el principio",
			["dw"] = "mm. 0 = el de una cabeza hexagonal normal. Con arandela, pon su diámetro"
		}),
		["sim.modal"] = ("Frecuencias propias y formas de modo. Sin caras fijas la pieza va libre (se descartan los 6 modos de sólido rígido). Ejemplo: comprobar que el primer modo de un soporte de motor queda por encima de 2000 Hz.", new Dictionary<string, string> { ["modes"] = "Cuántos modos calcular. Más modos tarda más" }),
		["sim.import_results"] = ("Trae resultados de otra herramienta (VTU/VTK de ANSYS, Abaqus o ParaView; también Abaqus .inp, Nastran y gmsh). Sus campos se ven en el visor y pueden gobernar lattices e isogrids.", new Dictionary<string, string> { ["path"] = "Ruta del fichero. Lo más cómodo es «Importar archivo»" })
	};

	private static string Key(string id)
	{
		if (Docs.ContainsKey(id) || !id.StartsWith("brep."))
		{
			return id;
		}
		return "geo." + id.Substring(5);
	}

	public static string Description(string nodeId, string fallback)
	{
		if (!Docs.TryGetValue(Key(nodeId), out (string, Dictionary<string, string>) value))
		{
			return fallback;
		}
		return value.Item1;
	}

	public static string? Help(string nodeId, string param, string? fallback)
	{
		string text = fallback;
		if (text == null)
		{
			if (!Docs.TryGetValue(Key(nodeId), out (string, Dictionary<string, string>) value) || !value.Item2.TryGetValue(param, out var value2))
			{
				return null;
			}
			text = value2;
		}
		return text;
	}
}

