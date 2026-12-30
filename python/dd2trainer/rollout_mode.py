"""Scope Advisor rollout parameters to one decision, including nested searches."""
from contextlib import contextmanager
from contextvars import ContextVar

screening_policy = ContextVar("screening_policy", default=None)
_workers = ContextVar("ordered_rollout_workers", default=None)


@contextmanager
def rollout_mode(workers):
    token = _workers.set(workers)
    try:
        yield
    finally:
        _workers.reset(token)


def rollout_arguments(default_threads):
    workers = _workers.get()
    if workers is None:
        return {"threads": default_threads}
    if workers == 1:
        return {"threads": 1}
    return {"threads": workers, "ordered": True}
