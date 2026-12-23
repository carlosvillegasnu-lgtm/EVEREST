# EVEREST

Plataforma para pasar de la idea a una pieza funcional con IA (Sherpa), sobre un núcleo
paramétrico y determinista. Proyecto personal de exploración.

Documento de estructura: https://claude.ai/artifact/TuH2M3z6DC7xJUBP2svbes

## De un texto o un croquis a la pieza
Escribe qué necesitas («manifold de agua a 25 L/min y 12 bar, 4 salidas arriba…») y EVEREST diseña la pieza con reglas de
física y de fabricación, la simula, la corrige y entrega un solo `.stp`: caras simples exactas y nudos orgánicos, unidos.
Rhino y Grasshopper, si están instalados, trabajan en segundo plano. Guía: [docs/ENCARGOS.md](docs/ENCARGOS.md).

## Estructura del repositorio (prevista)

| Carpeta | Contenido |
|---|---|
| `src/Everest.Core` | Grafo paramétrico: nodos tipados, unidades, caché por huella, recálculo incremental |
| `src/Everest.Geometry` | Nodos de geometría sobre PicoGK |
| `src/Everest.Api` | API ASP.NET Core + WebSocket + servidor MCP para Sherpa |
| `src/Everest.Jobs` | Cola de trabajos y ejecutores |
| `motor/` | Motor Python: OpenCascade, mallado, FEA y CFD; en `everest_engine/ingenieria`, las reglas de diseño |
| `ui-encargo/` | Pantalla del encargo: texto o croquis → pieza |
| `ui/` | Interfaz TypeScript + React + Vite, visor three.js, editor de nodos |
| `workers/` | Trabajadores Python (uv): OCCT, CoolProp, Cantera, Open3D… |
| `tests/` | Pruebas xUnit y casos de referencia |
| `docs/` | Registro de avance y decisiones |

## Arrancar
Doble clic en `iniciar.bat`. Se abre una ventana negra (el servidor; déjala abierta) y el navegador en
http://127.0.0.1:5199. El proyecto se guarda en `Documentos\Everest\proyecto` (grafo, proceso, registro y exportaciones).

No hace falta instalar nada: `app\Everest.exe` lleva .NET y PicoGK dentro.

## Motor de cálculo (STEP exacto y simulación)
La carpeta `motor` contiene el motor en Python: OpenCascade (build123d/OCP) para el STEP exacto, gmsh para mallar y
scikit-fem para el estático y el modal. EVEREST lo arranca solo cuando hace falta, a través de `motor\uv.exe`.

La primera vez descarga Python 3.12 y las librerías (unos 900 MB en `motor\.venv`). Para hacerlo antes, con el progreso
a la vista, ejecuta `preparar_motor.bat`. Necesita internet solo esa vez.

## Preparación para fabricar (sin software externo)
Familia **Preparación**: Máquina y material → Orientar → Placa de construcción → Soportes → Corte y rayado (CLI).
Familia **Proceso**: Simulación de proceso (deformación inherente), Acumulación de calor, Calibración (probeta en
voladizo) y Predeformar. Todo está hecho en EVEREST con código propio (vóxeles, OpenCascade y scikit-fem); no usa
librerías de Oqton ni de terceros con licencia. Ejemplos: «Brida de la pieza a la máquina» y «Calibración y predeformación».

## Conectar Sherpa
Sherpa usa Everest a través de `app\Everest.Mcp.exe` (servidor MCP). En la app de escritorio de Claude, añade a
`%APPDATA%\Claude\claude_desktop_config.json`, dentro de `mcpServers` (junto a los que ya tengas):

```json
"everest": { "command": "C:\\Users\\carlo\\Desktop\\EVEREST\\app\\Everest.Mcp.exe" }
```

Reinicia la app de Claude. Con Everest abierto, Sherpa tiene estas herramientas: `catalogo`, `estado`, `aplicar`,
`deshacer`, `rehacer`, `paso_proceso`, `exportar_stl`, `exportar` (STEP, STL, 3MF, CLI, VTU), `capa` y, para diseñar desde un
texto o un croquis, `encargo_leer`, `encargo_generar`, `encargo_estado`, `encargo_al_lienzo`, `reglas` y `grasshopper_leer`. Todo lo que hace aparece en el registro como «Sherpa».

## Desarrollo
- Núcleo: `dotnet watch --project src/Everest.Api` (necesita .NET 10 SDK).
- Interfaz: `cd ui && npm install && npm run dev` (http://localhost:5173, recarga en caliente).
- Pruebas: `dotnet test` y, para las reglas de diseño, `cd motor && python -m unittest discover -s pruebas`.
- Versión para Windows: `dotnet publish src/Everest.Api -c Release -r win-x64 --self-contained -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o app` (igual para `src/Everest.Mcp`).

## Reglas
- Sin documentos, código ni datos de terceros o de empleadores.
- Cada dato de proceso lleva fuente e incertidumbre.
- Un campamento no se da por cerrado sin pasar su puerta.
