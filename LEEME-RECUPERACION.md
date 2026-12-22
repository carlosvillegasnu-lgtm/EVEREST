# EVEREST-5: fuentes reconstruidas (22-12-2026)

| Parte | Origen | Estado |
|---|---|---|
| `motor/` (Python) | Dentro de EVEREST-5.exe | Código original completo |
| `src/` (C#) | DLL de EVEREST-5 descompiladas, usando el código original del 16-12 en todo lo que no había cambiado | Compila. Lo descompilado no tiene comentarios y algunas variables locales se llaman `num`, `array`... |
| `ui/` (React) | Fuentes del 16-12 | ANTIGUA: le falta todo lo añadido a la interfaz después |
| `ui-compilada-EVEREST-5/` | Dentro de EVEREST-5.exe | Interfaz de EVEREST-5 que funciona, pero compilada: no es editable |
| `tests/`, `docs/`, `README.md` | 16-12 | Antiguos: las pruebas posteriores no se han recuperado |
| `ejemplos/` | Dentro de EVEREST-5.exe | 13 proyectos |

No hay historial de git. `PROCEDENCIA.txt` dice, clase por clase, qué es original y qué está descompilado.

## Comprobado (en Linux, sin GPU)
- Compilan todos los proyectos. La aplicación de escritorio compila, pero no se ha abierto en Windows.
- Pruebas del 16-12: 53 de 54. Falla `EvaluationCanBeCancelledBetweenNodes`, y falla igual con las DLL originales.
- 7 de los 13 ejemplos dan exactamente los mismos resultados que las DLL originales.
- El autotest de física (`/api/verify`) se detiene en el caso del conducto («Entrada» no cae sobre una cara abierta). Las DLL originales hacen lo mismo.

## Para ejecutar
Requiere .NET 10 y uv. `uv sync --python 3.12` en `motor/`; `EVEREST_PYTHON` debe apuntar al Python de `motor/.venv`.
Publicar `src/Everest.Api` y copiar `ui-compilada-EVEREST-5` junto al ejecutable con el nombre `wwwroot`.
No se incluyen `uv.exe` ni el empaquetado en un solo .exe (`everest-payload.zip`), que hay que rehacer.
