"""Retain already-scored paired options for presentation, without touching the picker."""
from contextlib import contextmanager
from contextvars import ContextVar


_batches = ContextVar("advisor_comparison_batches", default=None)


@contextmanager
def capture_comparisons():
    batches = []
    token = _batches.set(batches)
    try:
        yield batches
    finally:
        _batches.reset(token)


def remember(moves, forecasts):
    active = _batches.get()
    if active is not None:
        batch = tuple(zip(moves, forecasts, strict=True))
        if len(batch) > 1:
            active.append(batch)


def next_option(batches, chosen, forecast, scores=None):
    """Only compare rows whose exact objects came from a shared sample batch."""
    if not forecast or not forecast.get("n"):
        return None
    scores = scores or {}
    for batch in reversed(batches):
        if not any(move == chosen and row is forecast for move, row in batch):
            continue
        valid = [(move, row) for move, row in batch if move != chosen and row.get("n")
                 and row.get("requested") == forecast.get("requested")
                 and not row.get("invalid") and not row.get("screened_out")]
        if valid:
            def order(pair):
                move, row = pair
                score = scores.get(move)
                policy = score[0] if score is not None and score[1] is row else row["win"]
                return policy, row["win"], row["clean"], -row["deaths"]
            return max(valid, key=order)
    return None
