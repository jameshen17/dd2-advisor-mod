"""Choose the best sampled action for a continuation."""
import random

from . import Battle, GameDb

class HeuristicAgent:
    def __init__(self, weights=None, samples: int = 4, seed: int = 0):
        self.weights = list(weights) if weights is not None else GameDb.default_weights()
        self.samples = samples
        self.rng = random.Random(seed)

    def scores(self, battle: Battle):
        return battle.heuristic_scores(self.weights, self.samples, self.rng.getrandbits(48))

    def act(self, battle: Battle):
        return max(self.scores(battle), key=lambda x: x[1])[0]
