"""Paired victory counts for the terminal Denial encounter only."""
import os

from .finals_scoring import rank_actions, tick
from .search import CONTINUATION_CAP, HYBRID_BATCH, InvalidRollout, SearchExhausted, merge


def applies(config, enemies, chapter):
    return (chapter in ("brain", "brain_extended")
            and config in {"mountain_boss_brain", *(f"mountain_boss_brain_{i}" for i in range(2, 6))}
            and any(e.startswith("boss_brain_lock_") for e in enemies))


# Estimate the next damage window before spending full-fight samples.
_LOCKS = {f"boss_brain_lock_{k}" for k in ("melee", "health", "ranged", "stress")}
_HOME = {"hellion": 1, "highwayman": 2, "jester": 3, "flagellant": 2, "plague_doctor": 4}
_DEFENSE = {"riposte": 5, "dodge": 4, "crit": 6, "block": 3}


def _pressure(queue, heroes, locks, after):
    value = 0
    for enemy in locks:
        i = enemy["index"]
        pending = tick(enemy)
        old = enemy["hp"] - pending
        if old <= 0:
            continue  # Already lethal on the lock's normal turn.
        ident, left, _, _, dot, tokens = after[i]
        melee = enemy["id"] == "boss_brain_lock_melee"
        # Melee denial can disable several heroes. Finishing any wounded
        # lock also removes one normal attack per round.
        weight = 1 + melee + (1 - old / enemy["max_hp"])
        hit = min(old, enemy["hp"] - left) if ident else old
        extra = max(0, dot - pending)
        value += weight * (hit + min(old - hit, 2.2 * extra))
        if not ident or left <= dot:
            value += 22 + 13 * (i in queue) + 12 * melee
        else:
            for name, _ in tokens:
                if name in ("combo", "blind", "weak", "vulnerable") and not enemy["tokens"].get(name):
                    value += 6 if name == "blind" else 3

    for h in heroes:
        name, hp, stress, rank, dot, tokens = after[h["index"]]
        if not name:
            value -= 50
            continue
        pending = tick(h)
        value += .65 * max(0, hp - h["hp"]) + 24 * (h["hp"] <= pending and hp > dot)
        value += 2 * (pending - dot) + 2 * (h["stress"] - stress)
        for key, stacks in tokens:
            value += max(0, stacks - h["tokens"].get(key, 0)) * _DEFENSE.get(key, 0)
        if rank and h["rank"] and name in _HOME:
            home = _HOME[name]
            value += 2 * (abs(h["rank"] - home) - abs(rank - home))
    return value


def shortlist(battle, board, legal, items, seed):
    """Rank skills within skills and bandages within bandages, never against each other."""
    if (os.environ.get("DD2_DENIAL_FOCUS", "1") == "0" or board.get("pending_input")
            or not callable(getattr(battle, "probe_eyes", None))):
        return []
    living = [a for a in board["actors"] if a["alive"] and not a["corpse"]]
    heroes = [a for a in living if a["team"] == "heroes"]
    locks = [a for a in living if a["team"] == "enemies"]
    if not locks or board.get("current") not in {a["index"] for a in heroes}:
        return []
    if any(e["id"] not in _LOCKS for e in locks):
        return []
    if any(legal[a].partition(" -> ")[0] != "item:bandages" for a in items):
        return []  # Keep the full search for untested supplies.

    def evaluate(act, label, key):
        if act in items:
            value = -board["actors"][act[1]]["hp"]
        elif label == "pass":
            value = -50
        else:
            samples = battle.probe_eyes(*act, 5, key)
            if len(samples) != 5:
                raise InvalidRollout("incomplete Denial probes")
            value = sum(_pressure(board["queue"], heroes, locks, s) for s in samples) / len(samples)
            if "the_last_laugh" in label:
                value += 19 if board["actors"][act[1]]["id"] == "highwayman" else 11
        return value, "locks", ""

    rows = rank_actions(board, seed, legal.items(), evaluate)
    return [(act, score) for act, score, _, _ in rows]


def _pair(ranking, items):
    skills = [a for a, _ in ranking if a not in items]
    if items and skills:
        return [next(a for a, _ in ranking if a in items), skills[0]]
    return [a for a, _ in ranking[:2]]


def choose(actions, items, budget, ledger, sample, validate=None, *, preview=None, ranking=()):
    """A given stage always has one denominator and continuation for all its candidates."""
    def counts(block, size):
        for row in block.values():
            if (row["requested"] != size or row["n"] + row["timeouts"] != size
                    or row["invalid"] or not 0 <= row["win"] <= 1):
                raise InvalidRollout("invalid terminal Denial sample")
        return {a: round(row["win"] * size) for a, row in block.items()}

    def leaders(wins):
        top = max(wins.values())
        return [a for a in wins if wins[a] == top]

    def progress(row):
        return tuple(row.get(k, 0.) for k in ("phase_progress", "boss_dmg", "key_dmg"))

    def eligible(tied):
        return [a for a in tied if a not in items] or tied

    if ranking:
        actions = _pair(ranking, items)
    size = ledger.admit(len(actions), budget.danger)
    if not size:
        raise SearchExhausted("no paired terminal Denial sample")
    rows = dict(zip(actions, sample(actions, size, False), strict=True))
    wins = counts(rows, size)
    tied = leaders(wins)
    if ranking:
        # Exact ties keep the immediate order. Do not award an item a tie.
        selected = eligible(tied)[0]
        if preview is not None:
            preview(selected, rows[selected])
        return selected, rows, {}
    if preview is not None:
        candidate = max(eligible(tied), key=lambda a: progress(rows[a]))
        preview(candidate, rows[candidate])
    extra = {}
    hybrid = False
    if len(tied) > 1:
        n = min(HYBRID_BATCH, ledger.remaining // (len(tied) * (1 + CONTINUATION_CAP))) if validate else 0
        if n:
            ledger.take(n * len(tied))
            extra = dict(zip(tied, validate(tied, n), strict=True))
            hybrid = True
        else:
            n = ledger.admit(len(tied), HYBRID_BATCH)
            if n:
                extra = dict(zip(tied, sample(tied, n, True), strict=True))
        if extra:
            tied = leaders(counts(extra, n))
            if not hybrid:
                for a in extra:
                    rows[a] = merge(rows[a], extra[a])
                from .rollout_comparisons import remember
                remember(extra, (rows[a] for a in extra))
    # A drug needs a strict victory advantage over every non-item finalist.
    selected = max(eligible(tied), key=lambda a: (progress(extra[a]) if hybrid else (), progress(rows[a])))
    return selected, rows, extra if hybrid else {}
