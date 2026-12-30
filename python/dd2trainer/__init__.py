"""Combat policy and simulator bindings."""

from . import _sim
from ._sim import NUM_FEATURES, Battle, GameDb

__all__ = ["GameDb", "Battle", "NUM_FEATURES", "load_db"]
if hasattr(_sim, "Run"):
    Run = _sim.Run
    __all__.append("Run")

_DB = None


def load_db(path: str | None = None) -> GameDb:
    """Load (and cache) the game data from the Steam install or ``path``."""
    global _DB
    if _DB is None or path is not None:
        _DB = GameDb(path)
    return _DB
