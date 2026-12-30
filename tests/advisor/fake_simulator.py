"""Deterministic test answers for two fictional moves. No production loader uses this module."""
import json

NUM_FEATURES = 1


def set_hold_stress(value):
    assert isinstance(value, int)


def set_overstress_line(enabled):
    assert isinstance(enabled, bool)


def unit(index, name):
    return dict(index=index, id=name, team="heroes" if not index else "enemies", rank=1,
                alive=True, corpse=False, hp=35, max_hp=35, stress=1, tokens={}, dots=[], dot_damage=[])


class GameDb:
    @staticmethod
    def default_weights():
        return [1.]

    def actor_info(self, name):
        return '{"tags": []}'


class Battle:
    round_limit = 12

    def __init__(self, winner):
        self.winner = winner
        self.requests = []

    def state_json(self):
        return json.dumps(dict(current=0, round=1, queue=[1], actors=[unit(0, "nova"), unit(1, "mist")]))

    def legal_actions(self):
        return [(0, 1), (1, 1)]

    def action_labels(self):
        return ["spark", "rain"]

    def set_tactic(self, tactic):
        assert tactic is None
        return []

    def copy_without_items(self):
        return self

    def heuristic_scores(self, weights, samples, seed):
        return [((0, 1), 13.), ((1, 1), 2.)]

    def rollouts(self, actions, weights, n, seed, key, **kwargs):
        self.requests.append((actions, n))
        return [dict(requested=n, n=n, invalid=0, timeouts=0, win=float(a == self.winner),
                     clean=float(a == self.winner), deaths=0) for a in actions]
