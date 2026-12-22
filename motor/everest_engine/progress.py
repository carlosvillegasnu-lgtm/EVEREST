"""Progress of a long order (an optimisation): a line {"id", "progress": {...}} before the answer, which EVEREST
shows while it waits. The answer itself still comes last, as one line."""
import json
import time

_out = None
_id = None
_last = 0.0


def bind(out, req_id):
    global _out, _id
    _out, _id = out, req_id


def report(text, fraction, live=None, every=0.25, **extra):
    """Sends at most one progress line every `every` seconds (the last one of a run always goes)."""
    global _last
    now = time.time()
    if _out is None or (now - _last < every and fraction < 1):
        return
    _last = now
    msg = {"id": _id, "progress": {"text": text, "fraction": float(fraction), "live": live, **extra}}
    _out.write(json.dumps(msg) + "\n")
    _out.flush()
