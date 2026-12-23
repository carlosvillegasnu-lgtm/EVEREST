# Del texto o el croquis a la pieza

Escribes qué necesitas, o lo dibujas a mano, y EVEREST diseña la pieza. No hay que tocar CAD.

## Usarlo

1. Con EVEREST abierto, pulsa **Nuevo encargo: texto → pieza**, abajo en el lienzo (o abre `http://127.0.0.1:5199/encargo`).
2. Escribe el encargo. Ejemplo: «Manifold impreso en aluminio para agua, 25 L/min a 12 bar. Espacio 200 x 90 x 80 mm.
   Entrada G1/2 por la izquierda. 4 salidas G1/4 arriba cada 45 mm. 4 tornillos M5.»
3. EVEREST enseña lo que ha entendido, lo que ha supuesto y un croquis acotado. Se corrige ahí mismo.
4. **Generar**. Con simulación son varias vueltas de unos minutos; sin ella, menos de uno.

Con un croquis en papel: pásale la foto a Claude con EVEREST conectado (MCP). Claude lee lo que está dibujado, sin inventar
medidas, y lo manda a la misma pantalla para que lo confirmes. EVEREST no lleva ningún lector de imágenes propio.

## Qué sale

En `encargos/<fecha>/` del proyecto: el `.stp` final (un solo sólido, con nombres y colores por cara), el `.stp` para
imprimir (sobrematerial y pilotos), `informe.html`, `encargo.json` y `resultado.json`. «Llevar al lienzo» lo convierte en un
nodo que sigue siendo paramétrico: cambias el caudal y la pieza se rehace, sin IA.

## Cómo decide

`motor/everest_engine/ingenieria/`, en este orden:

| Paso | Módulo | Qué hace |
|---|---|---|
| Encargo | `encargo.py` | Texto o datos → encargo completo. Lo que falta se supone y se dice |
| Fabricación | `fabricacion.py` | Proceso, máquina y material fijan ángulo, pared, canal mínimo y rugosidad **antes** de dibujar nada |
| Reglas | `reglas.py`, `fisica.py` | Cada número sale de una regla con fórmula, fuente y rango. Fuera de rango, avisa |
| Trazado | `trazado.py` | Prueba varias ramificaciones y sitúa los nudos con menos pérdida y masa que se puedan fabricar |
| Geometría | `geometria.py`, `nudos.py`, `union.py` | Tubos, codos, bocas y base en B-rep exacto; solo los nudos, en implícito → NURBS. Todo unido en un sólido |
| Mecanizado | `cnc.py` | La otra familia: bloque con taladros de broca estándar. Todo exacto |
| Comprobar | `comprobar.py` | FEA, CFD, voladizos, paredes, espacio y máquina, sobre la geometría final |
| Corregir | `bucle.py` | Lo medido corrige los números de las reglas, no la forma, y se repite. Cada vuelta aprende de la anterior cuánto responde la pieza |

## Rhino y Grasshopper (opcional)

Si hay Rhino 7 u 8, EVEREST arranca uno propio, minimizado, y le habla por un puerto local. No toca el que tengas abierto.

- **Nudos con Rhino**: mismas formas, con QuadRemesh y SubD. En las pruebas, de 4 a 7 veces menos caras y algo más suaves;
  a cambio, se separan un poco más del campo (p95 0,04–0,07 mm frente a 0,03–0,05).
- **Nodo Grasshopper**: recalcula un `.gh` con los valores que ponga EVEREST y trae el sólido exacto. Vale con cualquier
  plugin instalado. Es la manera de llevar tus definiciones al mismo flujo que el resto.

Sin Rhino todo lo demás funciona igual.

## Límites

- Familias: manifold de una entrada, impreso (LPBF) o mecanizado. Otra pieza necesita su propio modelo de reglas.
- El CFD necesita OpenFOAM. Si no está, el reparto y la pérdida salen del modelo 1D y el informe lo dice.
- El CFD usa celdas de 1/11 del canal más fino. Cerca de cumplir, el reparto se repite con otra malla (y con una tercera si no
  coinciden) y el informe da la diferencia. En cada estudio se simula también un tubo recto, para saber cuánto se separa el
  rozamiento de Churchill con esa malla, y se corrige la pérdida que se informa.
- No se comprueban fatiga, estanqueidad de los racores ni la deformación al imprimir. Está en cada informe.
- Las reglas marcadas «práctica habitual, sin contrastar» necesitan el dato de tu máquina.

## Pruebas

    cd motor && python -m unittest discover -s pruebas -v
    dotnet test
