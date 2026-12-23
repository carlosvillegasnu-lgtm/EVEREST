"""Reglas de ingeniería: funciones pequeñas con fuente, rango de validez y registro de cada uso.

Tipos: «dimensiona» (calcula una medida), «forma» (cambia la geometría), «limita» (prohíbe o corrige) y «comprueba»
(mide el resultado). Cuando una regla se usa fuera de su rango, el resultado se marca: EVEREST avisa, no inventa.
"""
import functools
import inspect
import math

CATALOGO = {}
_actual = None


class Regla:
    def __init__(self, id, tipo, titulo, formula, fuente, rango, comprobada, unidad, valida):
        self.id, self.tipo, self.titulo, self.formula = id, tipo, titulo, formula
        self.fuente, self.rango, self.comprobada, self.unidad, self.valida = fuente, rango, comprobada, unidad, valida

    def ficha(self):
        return {k: getattr(self, k) for k in ("id", "tipo", "titulo", "formula", "fuente", "rango", "comprobada", "unidad")}


class Cuaderno:
    """Todo lo que las reglas han decidido en un diseño, en orden."""
    def __init__(self):
        self.usos, self.avisos = [], []

    def __enter__(self):
        global _actual
        self._antes, _actual = _actual, self
        return self

    def __exit__(self, *_):
        global _actual
        _actual = self._antes

    def anota(self, regla, donde, entradas, valor, valida, motivo=""):
        self.usos.append({"regla": regla.id, "donde": donde, "entradas": entradas, "valor": valor, "valida": valida, "motivo": motivo})
        if not valida:
            self.avisa(f"{regla.titulo}{' (' + donde + ')' if donde else ''}: fuera de rango ({regla.rango}){'. ' + motivo if motivo else ''}")

    def avisa(self, texto):
        if texto not in self.avisos:
            self.avisos.append(texto)

    def valores(self):
        """El último valor de cada regla en cada sitio: lo que de verdad define la pieza."""
        ult = {}
        for u in self.usos:
            ult[(u["regla"], u["donde"])] = u
        return list(ult.values())


def _num(v):
    if isinstance(v, bool) or v is None or isinstance(v, str):
        return v
    try:
        f = float(v)
        return f if math.isfinite(f) else None
    except (TypeError, ValueError):
        return str(v)[:80]


def regla(id, tipo, titulo, formula, fuente, rango="siempre", comprobada="", unidad="", valida=None):
    """Decorador. La función recibe sus datos por nombre; «donde» (opcional) dice a qué zona de la pieza se aplica."""
    r = Regla(id, tipo, titulo, formula, fuente, rango, comprobada, unidad, valida)
    CATALOGO[id] = r

    def deco(f):
        sig = inspect.signature(f)

        @functools.wraps(f)
        def g(*a, donde="", **k):
            if _actual is None:              # dentro de un optimizador: solo el cálculo
                return f(*a, **k)
            b = sig.bind(*a, **k)
            b.apply_defaults()
            v = f(*b.args, **b.kwargs)
            ok = True if r.valida is None else bool(r.valida(v, **b.arguments))
            _actual.anota(r, donde, {n: _num(x) for n, x in b.arguments.items()}, _num(v), ok)
            return v
        g.regla = r
        return g
    return deco


def catalogo():
    return [r.ficha() for r in CATALOGO.values()]
