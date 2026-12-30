"""Screen actions in small batches and spend remaining samples on close or risky choices."""
from __future__ import annotations

import os
from dataclasses import dataclass
from itertools import combinations
from math import sqrt

HEURISTIC_SAMPLES = 8
ITEM_ROLLOUTS = 100

SCREEN_N = int(os.environ.get("DD2_V8_SCREEN", 16))
CLOSE_N = int(os.environ.get("DD2_V8_CLOSE", 48))
DANGER_N = int(os.environ.get("DD2_V8_DANGER", 96))
REFINE_EASY = int(os.environ.get("DD2_V8_REFINE_EASY", 16))
REFINE_N = int(os.environ.get("DD2_V8_REFINE", 48))
REFINE_DANGER = int(os.environ.get("DD2_V8_REFINE_DANGER", 128))
SAFE_CLEAN = 0.98    # every candidate this clean ...
SAFE_DEATHS = 0.02   # ... and this deathless = an obvious decision (survival-wise)
DEADLY_DEATHS = 0.15  # the best candidate still loses this many heroes per playout = deadly
BAND_CLEAN = 0.15    # candidates within this P(clean win) of the best stay in contention ...
BAND_DEATHS = 0.25   # ... or within this many expected deaths of the fewest


@dataclass(frozen=True)
class PilotBudget:
    screen: int = SCREEN_N
    close: int = CLOSE_N
    danger: int = DANGER_N
    refine_easy: int = REFINE_EASY
    refine: int = REFINE_N
    refine_danger: int = REFINE_DANGER
    heuristic: int = HEURISTIC_SAMPLES
    items: int = ITEM_ROLLOUTS


def live_budget() -> PilotBudget:
    return PilotBudget(SCREEN_N, CLOSE_N, DANGER_N, REFINE_EASY, REFINE_N, REFINE_DANGER)


def reduced_budget() -> PilotBudget:
    return PilotBudget(40, 80, 100, 80, 100, 150, 2, 60)


BOUNDED = PilotBudget(6, 14, 22, 4, 16, 24, HEURISTIC_SAMPLES, 8)
ORIGINAL = PilotBudget(40, 160, 400, 80, 200, 600)
CONTINUATION = PilotBudget(1, 1, 1, 0, 0, 0, 2, 1)
CONTINUATION_CAP = 24
HYBRID_BATCH = 4


class SearchExhausted(RuntimeError):
    """No terminal sample is available for any legal candidate."""


class InvalidRollout(SearchExhausted):
    """A sampled action or decision point was invalid."""


def timeout_fallback(scored, rows):
    """Use the one-ply ranking only for an entirely timed-out legal search.

    No win probability is implied. Do not conceal simulator errors, mixed
    terminal results or an unallocated budget behind a heuristic decision.
    """
    if not scored or not rows or not all(
        r.get("requested", 0) > 0 and r.get("timeouts") == r["requested"]
        and r.get("n") == 0 and r.get("invalid") == 0 for r in rows
    ):
        return None
    action, _ = max(scored, key=lambda row: row[1])
    return action, {}, [], {"mode": "timeout_heuristic", "timeouts": sum(r["timeouts"] for r in rows)}


class WorkBudget:
    def __init__(self, cap, *, parent=None):
        self.cap = cap
        self.parent = parent
        self.used = 0

    @property
    def remaining(self):
        own = self.cap - self.used
        return min(own, self.parent.remaining) if self.parent else own

    def take(self, cost):
        if cost > self.remaining:
            raise RuntimeError("combat decision exceeded rollout budget")
        self.used += cost
        if self.parent:
            self.parent.take(cost)

    def admit(self, candidates, n, *, reserve=0):
        size = min(n, max(0, self.remaining - reserve) // max(1, candidates))
        self.take(candidates * size)
        return size


def paired_uncertain(samples, *, margin=0.04):
    """Check the paired win and clean-win differences under unresolved outcomes."""
    for left, right in combinations(samples, 2):
        all_pairs = list(zip(left, right, strict=True))
        pairs = [(a, b) for a, b in all_pairs if min(a, b) >= 0]
        if not pairs:
            return True
        for threshold in (1, 2):
            low = sum((a >= threshold) - (b >= threshold or b == -2) for a, b in all_pairs)
            high = sum((a >= threshold or a == -2) - (b >= threshold) for a, b in all_pairs)
            if low != high and low <= margin * len(all_pairs) and high >= -margin * len(all_pairs):
                return True
            differences = [(a >= threshold) - (b >= threshold) for a, b in pairs]
            # Regularize the discordance estimate with two opposite virtual outcomes.
            n = len(differences) + 2
            delta = sum(differences) / n
            variance = (sum(x * x for x in differences) + 2) / n - delta * delta
            radius = 1.96 * sqrt(variance / n)
            if radius > margin and abs(delta) <= margin + radius:
                return True
    return False


def censored_candidates(rows):
    """Find candidates whose full-denominator win bounds could still change the leader."""
    if not rows:
        return []
    lower = max(row.get("win", 0) for row in rows.values())
    contenders = [action for action, row in rows.items()
                  if row.get("censored_win_bounds", (0, row.get("win", 0)))[1] >= lower - 1e-9]
    return contenders if len(contenders) > 1 and any(rows[a].get("timeouts") for a in contenders) else []


def empty_rollouts(requested=0):
    return {"n": 0, "requested": requested, "invalid": 0, "timeouts": 0, "win": 0.0, "clean": 0.0}


def merge(a: dict, b: dict) -> dict:
    """Combine two batches using their completed sample counts."""
    na, nb = a.get("n", 0), b.get("n", 0)
    from .combat_policy import rollout_summary

    counts = {"n", "requested", "invalid", "timeouts"}
    nonmeans = counts | {"win", "clean", "censored_win_bounds", "censored_clean_bounds"}
    if not na or not nb:
        out = {k: v for k, v in (a if na else b).items() if k not in nonmeans}
    else:
        out = {k: (a[k] * na + b[k] * nb) / (na + nb) for k in a if k not in nonmeans and k in b}
    for key in ("win", "clean"):
        out[key] = sum(source.get(f"terminal_{key}", source.get(key, 0)) * n
                       for source, n in ((a, na), (b, nb))) / max(1, na + nb)
        out.pop(f"terminal_{key}", None)
    out.update({k: a.get(k, 0) + b.get(k, 0) for k in counts if k in a or k in b})
    return rollout_summary(out)


def deadly(stats: list[dict], boss) -> bool:
    least = min(s["deaths"] for s in stats)
    top = max(s["clean"] for s in stats)
    return boss is not None or least >= DEADLY_DEATHS or top < 0.5


def obvious(stats: list[dict], boss) -> bool:
    if boss is not None or any(s.get("timeouts", 0) for s in stats):
        return False
    ordered = sorted(stats, key=lambda s: s["clean"], reverse=True)
    best = ordered[0]
    return best["clean"] >= SAFE_CLEAN and best["deaths"] <= SAFE_DEATHS and (
        all(s["clean"] >= SAFE_CLEAN and s["deaths"] <= SAFE_DEATHS for s in ordered)
        or (len(ordered) > 1 and best["clean"] - ordered[1]["clean"] >= 0.30)
    )


class AdaptiveRollout:
    """The `rollout` callable for tactics.choose: first call = screening of all candidates,
    later calls = refine of the finalists (choose passes its REFINE_N there)."""

    def __init__(self, boss=None, base=None, budget=None, clear_first=False, ledger=None, continuation=None):
        from .combat_policy import rollout_stats

        self.base = base or rollout_stats
        self.paired_screen = None
        self.allow_race = base is None and clear_first and getattr(boss, "key", "").startswith("boss_brain_lock_")
        self.budget = budget or live_budget()
        self.boss = boss
        self.clear_first = clear_first
        self.ledger = ledger
        self.continuation = continuation
        self.used_hybrid = False
        self.invalid = {}
        self.screen_rows = []
        self.screen_actions = ()
        self.screen_playouts = 0
        self.validation_playouts = 0
        self.override_playouts = 0
        self.calls = 0
        self.playouts = 0
        self.level = "easy"

    def _roll(self, battle, acts, weights, seed, n, reserve=0):
        if self.ledger is not None:
            n = self.ledger.admit(len(acts), n, reserve=reserve)
        if not n:
            return [empty_rollouts() for _ in acts]
        self.playouts += len(acts) * n
        from .rollout_mode import screening_policy
        screen = screening_policy.get()
        if (self.allow_race and self.calls == 1 and self.budget == BOUNDED and n == BOUNDED.screen
                and len(acts) > 3 and screen is not None):
            rows, samples = screen.paired_block(battle, acts, weights, seed, n)
            self.paired_screen = screen, samples
        else:
            rows = self.base(battle, acts, weights, seed, n)
        self.record(acts, rows, n)
        return rows

    def record(self, acts, rows, n):
        if len(rows) != len(acts):
            raise ValueError("simulator returned a different number of candidate rows")
        for action, row in zip(acts, rows):
            if "requested" in row and (row["requested"] != n or n != row["n"] + row["invalid"] + row["timeouts"]):
                raise ValueError("simulator returned inconsistent rollout counts")
            if row.get("invalid"):
                self.invalid[action] = self.invalid.get(action, 0) + row["invalid"]

    def _refine_size(self):
        return {"easy": self.budget.refine_easy, "close": self.budget.refine,
                "danger": self.budget.refine_danger}[self.level]

    def confirm(self, battle, acts, weights, seed, n):
        if self.used_hybrid:
            return [empty_rollouts() for _ in acts]
        before = self.playouts
        rows = self._roll(battle, acts, weights, seed, min(n, self._refine_size()))
        self.override_playouts += self.playouts - before
        return rows

    def validate(self, battle, acts, weights, seed, n):
        from .combat_policy import key_enemy, rollout_summary
        import json

        if self.ledger is None:
            return self._roll(battle, acts, weights, seed, self._refine_size())
        n = self._refine_size()
        rows = [empty_rollouts() for _ in acts]
        samples = [[] for _ in acts]
        hybrid = self.continuation is not None and self.level != "easy"
        cost = 1 + CONTINUATION_CAP if hybrid else 1
        key = key_enemy(json.loads(battle.state_json()))
        remaining = min(n, 2 * HYBRID_BATCH) if hybrid else n
        while remaining:
            batch = remaining if self.level == "easy" else HYBRID_BATCH
            size = min(batch, remaining, self.ledger.remaining // (len(acts) * cost))
            if not size:
                break
            self.playouts += size * len(acts)
            self.validation_playouts += size * len(acts)
            self.ledger.take(size * len(acts))
            if hybrid:
                self.used_hybrid = True
                block = [self.continuation(battle, a, weights, seed, size, key) for a in acts]
            else:
                from .rollout_mode import rollout_arguments

                options = rollout_arguments(int(os.environ.get("DD2_ROLLOUT_THREADS", "1")))
                block = battle.rollout_block(acts, list(weights), size, seed, key, **options)
            self.record(acts, [stats for stats, _ in block], size)
            for i, (stats, outcomes) in enumerate(block):
                rows[i] = merge(rows[i], rollout_summary(stats))
                samples[i].extend(outcomes)
            remaining -= size
            if self.level == "easy" or not paired_uncertain(samples):
                break
            seed = (seed * 31 + 0x2545F491) & 0xFFFFFFFF
        from .rollout_comparisons import remember
        remember(acts, rows)
        return rows

    def __call__(self, battle, acts, weights, seed, n):
        self.calls += 1
        if self.calls > 1:
            return self.validate(battle, acts, weights, seed, n)
        stats = self._roll(battle, acts, weights, seed, self.budget.screen)
        self.screen_playouts = self.playouts
        self.screen_rows = stats
        self.screen_actions = tuple(acts)
        valid = [s for s in stats if s.get("n", 1)]
        if valid and obvious(valid, self.boss) and len(valid) == len(stats):
            self.level = "easy"
            return stats
        self.level = "danger" if not valid or deadly(valid, self.boss) else "close"
        goal = self.budget.danger if self.level == "danger" else self.budget.close
        if not any(s["win"] for s in stats) or any(s.get("timeouts") for s in stats):
            keep = list(range(len(stats)))
        elif self.clear_first:
            top = max(s["win"] for s in stats)
            # The wide screening band allows promising actions to recover from 40-sample noise.
            keep = [i for i, s in enumerate(stats) if s["win"] >= top - BAND_CLEAN]
        else:
            top = max(s["clean"] for s in stats)
            least = min(s["deaths"] for s in valid)
            keep = [i for i, s in enumerate(stats)
                    if not s.get("n", 1) or s["clean"] >= top - BAND_CLEAN or s["deaths"] <= least + BAND_DEATHS]
        if goal > self.budget.screen and keep:
            if self.paired_screen is not None:
                screen, samples = self.paired_screen
                # Keep all three validation slots. Only skip supplemental screening.
                dropped = screen.eliminated(stats, samples, keep, minimum=3)
                keep = [i for i in keep if i not in dropped]
            reserve = 3 * HYBRID_BATCH * (1 + CONTINUATION_CAP if self.continuation is not None else 1)
            more = self._roll(battle, [acts[i] for i in keep], weights,
                              (seed * 31 + 0x2545F491) & 0xFFFFFFFF, goal - self.budget.screen, reserve)
            for i, s in zip(keep, more):
                stats[i] = merge(stats[i], s)
            from .rollout_comparisons import remember
            remember([acts[i] for i in keep], [stats[i] for i in keep])
        self.screen_playouts = self.playouts
        return stats


def choose_v8(battle, scored, weights, seed: int, k, style=None, plan=None, memory=None, rollout=None,
              top: int = 6, use_rules: bool = True, n=None, boss=None, budget=None,
              reinforcement=False, clear_first=False, pre_boss=False, ledger=None, continuation=None):
    """tactics.choose with the adaptive rollout budget. `rollout` (benchmarks) is the base
    rollout function the budget calls."""
    from .tactics import choose

    ar = AdaptiveRollout(boss, rollout, budget, clear_first, ledger, continuation)
    r = choose(battle, scored, weights, seed, k, style, plan, memory, rollout=ar, top=top,
               use_rules=use_rules, n=ar.budget.screen, boss=boss, reinforcement=reinforcement,
               clear_first=clear_first, pre_boss=pre_boss)
    if r is None and not ar.invalid:
        r = timeout_fallback(scored, ar.screen_rows)
        if r is not None:
            r[3]["table"] = [(action, row, 0, False) for action, row in zip(ar.screen_actions, ar.screen_rows, strict=True)]
    elif r is None:
        raise InvalidRollout(f"invalid tactical simulator rollouts: {ar.invalid}")
    if r is not None:
        r[3]["budget"] = {"level": ar.level, "playouts": ar.playouts,
                          "screen": ar.screen_playouts, "confirmation": ar.validation_playouts,
                          "override": ar.override_playouts,
                          "validation": "hybrid" if ar.used_hybrid else "fast"}
        if r[3].get("mode") == "timeout_heuristic":
            r[3]["budget"]["validation"] = "timeout_heuristic"
        r[3]["invalid_rollouts"] = [[a, n] for a, n in ar.invalid.items()]
    return r
