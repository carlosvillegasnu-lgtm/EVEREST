# Registro de avance

## 2026-12-13 — Campamento 0: primera versión
- Grafo paramétrico (`Everest.Core`): nodos tipados con unidades, huella SHA-256 por nodo, caché y
  recálculo solo aguas abajo, lotes atómicos, deshacer/rehacer, registro de acciones, mapa de proceso.
- Geometría (`Everest.Geometry`, PicoGK 2.4): caja, cilindro, tubo, esfera, unión, resta, intersección,
  vaciado, offset y redondeo; exportación de malla y STL.
- Volumen medido desde el campo de distancias (CalculateProperties de PicoGK da mal el volumen con
  cavidades cerradas; detectado por las pruebas). Error frente a analítico < 0,5 %.
- API local + servidor MCP para Sherpa (`Everest.Mcp`), con cada acción marcada como «sherpa».
- Interfaz: mapa de proceso, editor de nodos, visor 3D, parámetros con unidades, registro.
- 15 pruebas automáticas en verde, incluida la de la puerta.
- Comprobado en Windows (carlos-villegas): Everest.exe arranca y Sherpa conecta por MCP.
  Nota: Claude de Microsoft Store lee su configuración desde `Packages\Claude_*\LocalCache\Roaming\Claude`.
- **Puerta superada en Windows:** Sherpa construye tubo Ø20 × 1 mm + brida; pared 1 → 1,5 mm recalcula
  tubo y pieza (≈1 s), la brida sale de caché. Volúmenes: tubo 4.377 mm³ (analítico 4.359, +0,4 %).

## Campamento 0: CERRADO (2026-12-13)

### Puerta del campamento 0
Sherpa crea una pieza (tubo de 20 mm, pared 1 mm) y se ve en el visor; al cambiar la pared
a 1,5 mm solo se recalcula ese nodo.

## 2026-12-14 — Campamento 1, tramo 1: diseño unificado, panel de Sherpa, interfaz responsive
- Rendimiento: caja desde malla exacta, volumen con muestreo adaptativo de cortes, bbox rápido
  (bloque 120×120×205 a 0,2 mm: ~90 s → ~9 s). Corregido volumen falso a vóxel 0,1 mm.
- Progreso por nodo visible y cancelación al editar; Sherpa recibe el progreso en vez de agotar el tiempo.
- Conector: nodo «Importar malla» (STL binario, huella del fichero, vigilancia de cambios).
- Diseño = fase única con etapas: requisitos, concepto, geometría, análisis, optimización y adaptación
  al proceso. Los nodos llevan etapa; filtrar por etapa atenúa el resto. Migración del mapa antiguo.
- Panel de Sherpa plegable (Ctrl+.): actividad agrupada, progreso y mensajes. Sin API: los mensajes se
  guardan en el proyecto y Sherpa responde con la operación `message`.
- Interfaz responsive (escritorio, portátil, estrecho) con divisores arrastrables.
- 25 pruebas automáticas en verde.

### Siguiente: tramo 2
Tipos de geometría B-rep / malla / campo, enlace vivo con Rhino por GUID y Rhino.Compute.

## 2026-12-14 — Rediseño UX/UI (skill frontend-design)
- Dirección: taller de ingeniería AM. Grafito neutro, ámbar del baño fundido como único acento fuerte,
  texto en blanco papel, glaciar solo para Sherpa. Tipografía Barlow (herencia DIN) incluida en la app.
- Fases en la cabecera (Proyecto / Diseño ▾ con etapas y estado): se recuperan ~80 px para trabajar.
- Indicador de cumplimiento de requisitos en la cabecera (pendiente de los nodos de requisitos).
- Selección múltiple (caja, Mayús, Ctrl+A, Esc) con barra: mover a etapa, agrupar en bloque, eliminar.
- Bloques con nombre plegables (add_frame / update_frame / remove_frame): plegado, sustituye a sus nodos
  y sus conexiones exteriores. No cambian ningún resultado.
- Controles con contraste (bordes visibles, flecha propia, foco ámbar). Nodo simplificado.
- Visor con rayado de capas y eje Z de construcción en ámbar. Pestaña Requisitos preparada.
- 26 pruebas automáticas en verde.

## 2026-12-14 — Campamento 1, tramo 2: herramientas A, B y C
**A. Trabajo diario**
- Proyectos: menú en el nombre del proyecto (nuevo, guardar como, abrir), en Documentos\Everest.
- Nodos Transformar (mover, rotar, escalar respecto al origen o al centro), Simetría (conserva el
  original si se quiere), Patrón lineal y Patrón polar.
- Exportar a STL o 3MF (3MF en mm con el material; la pieza de prueba ocupa 19 MB frente a 89 MB en STL).
- Parámetros de lista cerrada (tipo, eje, plano…) como desplegables; los de sí/no como Sí/No.

**B. Lattices**
- Lattice TPMS: gyroid, Schwarz P, diamante y Neovius, con espesor que varía de abajo a arriba.
- Lattice de barras: cúbica, BCC, FCC y octet (con límite de barras para no colgar la app).
- Piel y relleno: deja una piel del espesor pedido y rellena el interior con TPMS.

**C. Requisitos y análisis**
- Material del proyecto (8 aleaciones AM con su densidad nominal) y masa en cada nodo. Cambiar el
  material no recalcula ninguna geometría.
- Requisitos (métrica de un nodo, criterio ≤, ≥ o =, valor): indicador «Cumple X de Y» en la cabecera,
  insignia en el nodo y pestaña Requisitos con alta y baja.
- Análisis de voladizos: área y % de la superficie que necesita soporte (ángulo crítico configurable;
  no cuenta lo apoyado en la placa). Se colorea en el visor. Interruptor «Voladizos a 45°» en cualquier pieza.
- Análisis de paredes finas: volumen más fino que el espesor mínimo, en rojo sobre la pieza translúcida.
- 35 pruebas automáticas en verde (conservación de volumen al transformar, nº de copias de los patrones,
  fracción de volumen del gyroid, área de voladizo de una esfera frente al valor analítico, placa fina
  frente a bloque, masa con material, requisitos que cumplen y que no).

### Pieza de prueba
Brida Ø90×6 con 6 taladros en patrón polar + cuerpo Ø50×60 aligerado con piel 1,5 mm y gyroid 0,9 mm,
en vóxel 0,4 mm: se calcula en ~13 s. El análisis marca el 37 % del volumen como pared fina: el gyroid de
0,9 mm está por debajo del mínimo de 1 mm, que es justo lo que debe detectar.

### Pendiente
- Ops nuevas en la descripción de Sherpa (el Everest.Mcp.exe no se puede sustituir con la app de Claude abierta).
- Siguiente: tramo Rhino (B-rep, objeto vivo por GUID), reparación de mallas y rendimiento de offsets.

## 2026-12-14 — Campamento 1, tramo 3: importar, superficies, isogrids, conformes y manifolds
**Importar archivo** (botón o arrastrar al lienzo): STL binario y ASCII, 3MF (con unidades y transformaciones) y
STEP. El STEP se tesela en la propia app con OpenCascade (occt-import-js, WebAssembly) y conserva sus caras B-rep.
Prueba: brida STEP de build123d, 13 caras, volumen 48 705 mm³ frente a 48 721 exactos (−0,03 %).

**Seleccionar superficie** (nodo con salida «superficie»): clic en el visor (Mayús añade), por orientación, por número
de cara o todo. En un STEP elige la cara exacta (cara superior de la brida: 3 893,6 mm² frente a 3 892 a mano);
en geometría de vóxel crece por la superficie hasta un borde vivo (tolerancia de giro). Se ve en ámbar sobre la pieza.
- **Engrosar superficie**: la selección se convierte en sólido (herramienta de corte, zona prohibida, refuerzo).
- **Cortar con superficie**: corta por la selección prolongada y conserva un lado (también como límite de diseño).

**Isogrid en superficie**: isogrid, orthogrid, anisogrid, panal hexagonal y kagome. Rebajar cajeras o añadir
nervios, nudos reforzados, marco en el borde, giro, desarrollo plano o cilíndrico (en cilindro la celda se ajusta
para cerrar la vuelta). Fades de ancho (u, v o radial) y de celda (a lo largo de u o v, sin romper los nervios).
Prueba: orthogrid en placa 100×100, el material quitado coincide con el cálculo a mano (±12 %).

**Lattice conforme**: TPMS que sigue la superficie (u, v, profundidad), con piel exterior, núcleo macizo o hueco,
fade de espesor (incluido con la profundidad), desarrollo plano o cilíndrico.

**Manifold**: rutado A* de una entrada a N salidas dentro del espacio de diseño y fuera de las zonas prohibidas
(entradas opcionales), con tronco compartido entre ramas. Sección en gota o diamante con el vértice hacia +Z
(autoportante en LPBF) o redonda (penaliza tramos tumbados). Salidas: cuerpo con canales y fluido.
Prueba: área de la gota igual a la analítica (π + 0,215)·r² (±4 %); rutado que esquiva un pasante.

**Motor**: entradas opcionales en los nodos; árbol BVH para la distancia a superficie (antes rejilla, inservible
para puntos lejanos). 42 pruebas automáticas en verde.

### Límites conocidos
- Velocidad: isogrid y lattice conforme tardan 20–45 s en una pieza de 80 mm a 0,3 mm (cálculo punto a punto en un hilo).
- El desarrollo es plano o cilíndrico; superficies libres muy curvas necesitarán un desarrollo propio (UV).
- Los campos de adaptación aún no vienen de FEA: llegarán con CalculiX como campo de entrada.
- B-rep paramétrico: no incluido. Propuesta: build123d (OpenCascade, Python) como motor B-rep a la par de PicoGK.

## 2026-12-14 — Campamento 2, tramo 1: STEP exacto y simulación
**STEP sin convertir a malla.** Un motor de cálculo en Python (carpeta `motor`, OpenCascade vía build123d/OCP)
mantiene el sólido exacto (B-rep) en todo el flujo. Solo se pasa a vóxeles cuando entra en una operación de vóxel
(lattices, isogrids…), y esa conversión se reutiliza.
- Nodos B-rep: STEP exacto, caja y cilindro exactos, mover, unión, resta e intersección, redondeo o chaflán (todas las
  aristas o las de las caras elegidas) y **sobreespesor de mecanizado por cara**.
- Las caras elegidas en el visor son caras de OpenCascade.
- Exportar: STEP desde B-rep; desde vóxel, **CLI** (cortes por capa directos, sin STL) además de STL y 3MF; resultados a VTU.
- Pruebas: volumen del STEP exacto; sobreespesor de 1 mm en la cara superior de la brida = +3892 mm³ (su área exacta);
  taladro pasante = π·5²·7.

**Simulación** (gmsh + scikit-fem, en mm-N-MPa):
- Estático lineal: caras fijas, hasta dos cargas (fuerza total en N y/o presión en MPa). Von Mises, desplazamientos,
  coeficiente de seguridad a fluencia según el material del proyecto (E, ν y límite elástico, sustituibles en el nodo).
- Modal: N primeros modos, con o sin caras fijas (libre-libre descarta los 6 de sólido rígido).
- Malla: tetraedros cuadráticos desde el STEP exacto; hexaedros desde la ocupación de vóxeles para piezas de vóxel.
- Validación con la viga en voladizo 100×10×10 de Ti-6Al-4V: flecha 0,3516 frente a 0,3515 mm (teoría),
  primer modo 817,9 frente a 818,7 Hz; con hexaedros, flecha al 99,4 % y tensión 59 frente a 60 MPa.
- Importar resultados: VTU, VTK, Abaqus .inp, Nastran y gmsh .msh (meshio). Campos de puntos y de celdas.
- Los resultados son un tipo de dato («campo»): el visor los pinta con mapa de color, leyenda, deformada exagerada y
  animación de modos; y **los fades de isogrids y lattices conformes pueden seguir un campo** (p. ej. más espesor de
  lámina donde hay más tensión).
- Requisitos nuevos: Von Mises máxima, coeficiente de seguridad, desplazamiento máximo, primera frecuencia.

### Límites
- Modal hasta 250 000 grados de libertad; un modelo de ~95 000 tarda ~100 s. El estático usa AMG y escala mejor.
- Los valores de material son nominales; sustitúyelos en el nodo si tienes datos del proceso.
- Optimización topológica: el camino está preparado (malla, cargas y campos); falta el bucle SIMP.

## 2026-12-14 — Rendimiento y calidad visual
- Visor: normales suavizadas con ángulo de pliegue (35°) y alisado de Taubin solo para mostrar. Antes cada triángulo
  se pintaba plano y se veía la rejilla de vóxeles; la geometría ya era precisa (1 µm de error en una esfera).
- STEP: teselado 4 veces más fino (5 µm de cuerda), las caras curvas ya no salen facetadas al pasar a vóxel.
- Cálculo campo a campo en paralelo en todos los núcleos (PicoGK muestrea en la rejilla: se tabula antes).
- Isogrid y lattice conforme sin offsets de toda la pieza; árbol de búsqueda con triángulos grandes subdivididos.
- Manifold: espacio libre por distancia en paralelo; canales evaluados solo dentro de una envolvente de barras.
- Tiempos con 2 núcleos (brida de ejemplo, vóxel 0,3): isogrid 43 → 7 s, manifold 45 → 7 s, conforme 18 → 11 s.
- Selector de vóxel con niveles: borrador (0,5), trabajo (0,3), final (0,15), final fino (0,1).

## 2026-12-14 — Usabilidad, lattices graduados y ejemplos
- **Se quedaba pillado**: la búsqueda del punto de resultados más cercano (fades según un campo) crecía con el cubo de
  la distancia; ahora es un árbol k-d con cajas (20 000 consultas en 0,1 s, a cualquier distancia). Además, todo
  cálculo largo se puede **Detener** (cabecera), también una simulación, y luego **Recalcular**.
- **Lattice graduado** (estilo Hyperganic): transición de un TPMS a otro (gyroid → diamante, Schwarz P…) y espesor
  variable según un eje, la distancia a un punto o un **campo de simulación**. El estático da ahora también la
  **energía de deformación**, el campo natural para graduar lattices y para optimizar.
- **Selección de superficies**: al pasar el ratón se resalta la cara (exacta en STEP); clic añade, clic en una elegida
  la quita; «Quitar todo». Al hacer clic en el nodo de selección, el visor cambia solo a él.
- **Paleta de nodos** a la izquierda: familias con color (también en la tarjeta del nodo), buscador, clic o arrastrar
  al lienzo, y la explicación del nodo bajo el puntero.
- **Etapas** retiradas de la interfaz (el filtro confundía); los bloques con nombre siguen para agrupar.
- **Descripciones y ayudas** de los 39 nodos y todos sus campos, con ejemplos (NodeDocs.cs); visibles bajo cada campo.
- **Vista en sección** (X, Y, Z) para ver lattices y canales por dentro.
- **Ejemplos** (menú del proyecto → Ejemplos, se abre una copia): soporte aligerado según tensión, panel con isogrid
  y fade, virola con lattice conforme, manifold LPBF 1 a 3, transición de lattices, brida lista para mecanizar.
  Construirlos destapó un fallo: al cambiar de proyecto, la caché apuntaba a ficheros del anterior (corregido).
- 48 pruebas automáticas en verde.

## 2026-12-16 — Preparación para fabricar y simulación de proceso (F1–F4)
Objetivo: no depender de Oqton 3DXpert para preparar piezas LPBF. Todo con código propio; nada de sus librerías.
- **Datos nuevos** entre nodos: máquina (`machine`), placa (`build`: piezas en coordenadas de placa y soportes) y capas
  (`layers`). Conectar sin indicar puerto de salida toma la salida que encaja con la entrada.
- **Máquina y material**: placa y altura (genéricas o a medida), capa, ángulo crítico, distancia entre pasadas,
  compensación del haz, velocidades, recubrimiento, láseres y deformación inherente (teórica −(1−ν)σy/E o calibrada).
- **Orientar**: puntúa cientos de direcciones (y las normales medias de las caras planas grandes, exactas aun en
  vóxel) por volumen de soporte, área en voladizo y altura; afina alrededor de las mejores. Un STEP sigue exacto
  (transformación en OpenCascade). Prueba: una placa inclinada 35°/20° vuelve a quedar tumbada (4 mm de alto, 0 soporte).
- **Placa de construcción**: copias, hasta 4 piezas distintas, colocación automática en filas o manual, altura sobre
  la placa, comprobación de que cabe.
- **Soportes**: por columnas a partir del campo de distancia (normal con el gradiente, ángulo crítico), hasta la
  placa o también sobre la pieza. Bloque (paredes en rejilla con dientes en el contacto y ventanas para el polvo),
  conos o macizo. El mismo campo da el cuerpo 3D, las pasadas de cada capa y la zona de la simulación. Prueba: una T
  de 40 mm con alas de 15 × 10 lleva soporte solo bajo las alas (282 mm² frente a 300; 10 mm de alto).
- **Corte y rayado**: contornos con marching squares sobre el campo de distancia (con compensación del haz), rayado
  alterno, por franjas o por islas con giro por capa, soportes de bloque como pasadas sueltas. Escribe **CLI** (ASCII,
  µm, etiquetas pieza/soporte), **lo vuelve a leer y lo compara** con la pieza (0,01–0,03 % de diferencia de área) y
  estima el **tiempo de construcción**. En el visor se recorren las capas (contorno, rayado y soportes; la pieza se
  corta a esa altura).
- **Simulación de proceso** (motor Python, malla regular de hexaedros): activación por capas de cálculo con la
  deformación inherente, placa empotrada; después corte de la placa y retirada de soportes liberando sus fuerzas.
  Campos: deformación en placa, tras corte y final, tensión residual y elevación frente a la rasqueta. Métricas
  para requisitos. Rendimiento: AMG con resolución directa en el nivel grueso (con el pseudoinverso por defecto se
  quedaba minutos); 40 000 celdas ≈ 2,5 min con 2 núcleos.
- **Acumulación de calor**: índice 0–1 de material por debajo (cono), en segundos.
- **Calibración**: probeta en voladizo (viga sobre bloque y soportes); con la subida medida de la punta sale la
  deformación inherente calibrada (escala lineal, comprobado ×2 → ×2).
- **Predeformar**: deforma la pieza al revés, rehace los soportes y repite; 0,27 → 0,004 mm en la prueba.
- Exportación: placa en STL o 3MF (piezas y soportes por separado), capas en CLI.
- Sherpa: herramientas `exportar` (cualquier formato) y `capa`; las métricas nuevas sirven para requisitos.
- Ejemplos nuevos: «Brida de la pieza a la máquina» (2 bridas, soportes, islas, 975 capas, 9,8 h, simulación y
  calor) y «Calibración y predeformación».

### Límites
- El material de la simulación de proceso es elástico: con la deformación teórica las tensiones superan el límite
  elástico (indican plastificación). Las deformaciones son orientativas hasta calibrar con la probeta.
- Los formatos nativos de cada máquina no se escriben: CLI y 3MF/STL, que el software de la máquina importa.
- Soportes en árbol, rayado de up/down-skin y estrategias por zonas: pendientes.


## 2026-12-23 — De un texto o un croquis a la pieza (fases 1 a 5)
Objetivo: no tocar CAD. Se escribe o se dibuja a mano qué hace falta y EVEREST diseña, simula y corrige la pieza. Guía:
[ENCARGOS.md](ENCARGOS.md).
- **Exacto + orgánico en un solo `.stp`**: tubos, codos, bocas y base en B-rep; solo los nudos nacen de un campo implícito y
  se ajustan a NURBS. En las piezas impresas de prueba, entre el 83 y el 92 % del área es exacta. El STEP se vuelve a leer: un
  sólido válido y el mismo volumen (0,000 % con nudos de EVEREST; hasta 0,006 % con nudos de Rhino).
- **Fabricación desde el paso 0**: perfil de proceso, máquina y material con la fuente de cada dato. Dos familias: impresa
  (LPBF) y mecanizada (bloque con brocas estándar, 100 % exacta). 18 reglas con fórmula, fuente y rango; el informe dice cuáles
  han decidido cada medida.
- **Corrección automática**: el CFD da a cada bifurcación su coeficiente de pérdida y el FEA a cada zona su espesor; se
  rehace la pieza y se repite.
- **Rhino y Grasshopper en segundo plano**, opcionales: nudos con QuadRemesh + SubD y nodo Grasshopper.
- Pantalla `/encargo`, nodos «Pieza desde un encargo» y «Grasshopper» y 6 herramientas nuevas para Claude (MCP).

### Fallos que ha destapado la prueba con encargos al azar
- La pieza podía salirse del espacio pedido o llegar a una boca por dentro de la rosca. Ahora el trazado lo impide y se mide.
- Una ventana de aligerado mordía la pared de otro tramo.
- Un canal en gota no enlazaba con el vertical redondo tras el codo: quedaban paredes de 0,1 mm. Ahora hay transición reglada.
- Las superficies de algunos nudos se plegaban al apretar la tolerancia. `subd.fit(best=True)` se queda con la mejor vuelta:
  en el nudo más difícil, 8 de 8 mallas de control salen limpias; antes, 1 de 11.
- El CFD engañaba: con celdas de 1/9 del canal, la misma pieza daba de un 5 a un 14 % de desvío según la celda. Ahora, 1/11,
  segunda malla cerca de cumplir y tercera si no coinciden. El sesgo fijo de rozamiento (−16 %) tampoco valía para todos los
  diámetros: se mide en cada estudio con un tubo recto de control.
- El reparto se pasaba de largo de una vuelta a otra. Ahora cada vuelta estima, con las dos últimas medidas, cuánto cambia la
  pérdida de cada rama con su diámetro. En la prueba sintética: 25 → 12 → 1 % frente a 25 → 12 → 11 % (y 6 % en la quinta).
- En el bloque mecanizado, la corrección saltaba a brocas lejanas (de 6 a 11 mm), donde lo medido ya no vale, y el desvío subía
  del 18 al 42 %. Ahora alejarse cuesta, como en las impresas.
- En el PC, dos de las primeras tandas con nudos de Rhino acabaron mal: una no llegó a cumplir y otra no se dejó unir. Ahora un
  nudo poco fiel se repite con otro parche y, si no se deja unir, lo hace EVEREST y lo dice. Después, 4 de 4 tandas seguidas
  cumplen (de 140 a 142 MPa).
- El límite de pérdida de carga se comparaba con la presión estática del CFD y se enseñaba la total. Ahora es la misma.

### Resultados del bucle (FEA + CFD sobre la pieza final)
| Encargo | Vueltas | Tensión (admisible) | Desvío de reparto (≤ 5 %) |
|---|---|---|---|
| Agua, AlSi10Mg, 12 bar, 1 a 4 | 2 | 62 → 63 MPa (100) | 28,2 → 3,3 % (±1,4 entre mallas) |
| Aceite, 316L, 210 bar, 1 a 3 | 3 | 262 → 160 → 139 MPa (145) | 9,4 → 2,8 % (±0,4) |
| Aceite, bloque 6082 mecanizado, 160 bar, 1 a 3 | 2 | 73 → 72 MPa (97) | 17,9 → 4,2 % (±0,1) |

El CFD no se repite exactamente: otra tanda del caso de agua, con el mismo primer diseño, dio 29,9 % y acabó en 3 vueltas con 1,7 % (±2,3).
Por eso cerca de cumplir se contrasta con más mallas y se informa la dispersión.

Encargos al azar, con y sin zonas prohibidas (sin simular): 21. Dan 17 piezas correctas y 4 rechazos con su motivo, porque no
hay trazado fabricable en ese espacio o las bocas se pisan. Croquis sintéticos leídos por Claude a partir de la imagen: 5 de 5.

En Windows: la aplicación completa arranca, usa Rhino 8 para los nudos y corrige sola la pieza de aceite de 257 a 140 MPa en tres
vueltas y unos 90 s (332 caras en vez de 726). El nodo Grasshopper recalcula el colector de la turbina a otra potencia. Allí no
hay OpenFOAM: el reparto queda en el modelo 1D.

### Límites
- Una sola familia: manifold de una entrada, impreso o mecanizado.
- Sin OpenFOAM el reparto no se corrige, y el modelo 1D solo no basta: da por bueno el primer diseño del bloque mecanizado, que
  en el CFD se desvía un 18 %.
- Los croquis de prueba son dibujos generados que imitan el trazo a mano; faltan fotos de croquis reales.
- Nada se ha fabricado ni ensayado. Fatiga, estanqueidad y deformación al imprimir no se comprueban en este flujo.
- Pruebas .NET: 56 de 57. `EvaluationCanBeCancelledBetweenNodes` ya fallaba con las bibliotecas originales de EVEREST 5.
