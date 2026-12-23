# Decisiones

| Fecha | Decisión | Motivo |
|---|---|---|
| 2026-12-13 | Plataforma por funcionalidades, no por familias de pieza | Las familias serán plantillas hechas con la herramienta |
| 2026-12-13 | Núcleo determinista; la IA propone y orquesta | Ninguna cifra de dimensionado sale del modelo de lenguaje |
| 2026-12-13 | Diseño paramétrico con recálculo incremental | Iterar con cambios pequeños, no desde cero |
| 2026-12-13 | C#/.NET 10 + PicoGK como núcleo | Lenguaje nativo de PicoGK; rápido y tipado |
| 2026-12-13 | API única para interfaz y Sherpa (MCP) | Todo lo que hace la IA es visible y deshacible |
| 2026-12-13 | CFD por Lattice-Boltzmann sobre vóxel; OpenFOAM solo para validar | Sin mallado, encaja con el núcleo vóxel |
| 2026-12-13 | Proyecto personal, sin datos de empleadores | Propiedad intelectual |
| 2026-12-14 | Diseño = todo hasta la pieza final (requisitos → adaptación al proceso) en un solo grafo | Flujo continuo; demasías y variantes por proceso son paramétricas |
| 2026-12-14 | Sherpa dentro de Everest sin API de pago por ahora: panel con mensajes guardados en el proyecto | No añadir costes; la API se valorará más adelante |
| 2026-12-14 | Geometría con tres tipos (B-rep vía Rhino.Compute, malla, campo PicoGK); convertir solo cuando la operación lo exige, con nodo visible | Trazabilidad con Rhino sin pasar por STL |
| 2026-12-22 | Encargo → reglas → pieza: una capa que decide encima de los nodos | El objetivo es no tocar CAD: entra un texto o un croquis a mano |
| 2026-12-22 | Lo simple en B-rep exacto y solo los nudos en implícito, unidos en un `.stp` | Superficies limpias, roscas y planos mecanizables, y se abre en cualquier CAD |
| 2026-12-22 | El perfil de fabricación entra en el paso 0; impreso y mecanizado son familias de geometría distintas | Una pieza pensada para un proceso no se arregla al final para otro |
| 2026-12-22 | La simulación corrige los números de las reglas, no la forma | La pieza sigue siendo paramétrica y repetible sin IA |
| 2026-12-22 | EVEREST no lee imágenes: el croquis lo lee Claude por MCP y la persona confirma antes de generar | Sin API de pago y sin medidas inventadas |
| 2026-12-22 | Rhino y Grasshopper, opcionales y en un Rhino propio en segundo plano | EVEREST es abierto y no puede depender de una licencia |
