"""Collect simulator rule diagnostics without changing action ranking."""
from collections import Counter
from contextlib import contextmanager
from contextvars import ContextVar
from functools import wraps
import logging

from . import GameDb

_active = ContextVar("dd2_rule_coverage", default=None)
_log = logging.getLogger(__name__)


@contextmanager
def rule_coverage():
    parent = _active.get()
    if parent is not None:
        parent.update(dict(GameDb.runtime_coverage()))
    else:
        GameDb.runtime_coverage()
    counts = Counter()
    token = _active.set(counts)
    try:
        yield counts
    finally:
        counts.update(dict(GameDb.runtime_coverage()))
        _active.reset(token)
        if parent is not None:
            parent.update(counts)
        elif counts:
            _log.info("Simulator rule coverage diagnostics %s", dict(sorted(counts.items())))


def with_rule_warnings(decide):
    @wraps(decide)
    def wrapped(*args, **kwargs):
        with rule_coverage() as counts:
            decision, warnings = decide(*args, **kwargs)
        return decision, warnings + [f"Simulator rule coverage [{count}]: {key}"
                                     for key, count in sorted(counts.items())]

    return wrapped
