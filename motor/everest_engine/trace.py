"""What worked on each request: every span names the library and the operation, with its own time (children excluded).
The engine returns the spans with each answer, so EVEREST can show which library did what and for how long."""
import contextlib
import functools
import time

_spans = {}   # (lib, op) -> [self ms, calls]
_stack = []   # child time accumulated per open span


@contextlib.contextmanager
def span(lib, op):
    t = time.perf_counter()
    _stack.append(0.0)
    try:
        yield
    finally:
        dt = (time.perf_counter() - t) * 1000
        child = _stack.pop()
        if _stack:
            _stack[-1] += dt
        s = _spans.setdefault((lib, op), [0.0, 0])
        s[0] += dt - child
        s[1] += 1


def traced(lib, op):
    def deco(f):
        @functools.wraps(f)
        def g(*a, **k):
            with span(lib, op):
                return f(*a, **k)
        return g
    return deco


def reset():
    _spans.clear()
    _stack.clear()


def take():
    out = [{"lib": lib, "op": op, "ms": round(v[0], 2), "n": v[1]} for (lib, op), v in _spans.items()]
    reset()
    return out
