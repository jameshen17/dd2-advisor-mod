"""Shared scoring and stable ordering for the terminal chapter policies."""


def tick(actor):
    return sum(damage for damage, turns in actor["dot_damage"] if turns)


def health(actor):
    return actor["hp"] - sum(damage for damage, turns in actor["dot_damage"] if turns > 0)


def unit_result(actor, hit=0, *, token_instances=False):
    ident = actor["id"] if actor["alive"] and not actor["corpse"] else ""
    if token_instances:
        tokens = [(token, stacks) for token, stacks, *_ in actor["token_instances"]]
        dot = sum(damage for damage, turns in actor["dot_damage"] if turns > 0)
    else:
        tokens = actor["tokens"].items()
        dot = tick(actor)
    return ident, actor["hp"], actor["stress"], actor["rank"] or 0, dot, hit, tokens


def care(heroes, after, *, home=None, duelist=None):
    """Score the same hero state changes with the validated chapter weights."""
    value = 0
    for hero in heroes:
        index = hero["index"]
        ident, hp, stress, rank, dot, _, tokens = after[index]
        if not ident:
            value -= 140 if home is None else 80
            continue
        old_hp = hero["hp"]
        stress_relief = hero["stress"] - stress
        if home is None:
            # A duel needs enough HP to survive the next tick.
            old = health(hero)
            new = hp - dot
            priority = 2 if index == duelist or old <= 8 else 1
            gain = max(-25, min(25, new - old))
            saved = int(new > 0) - int(old > 0)
            value += priority * (gain * 1.4 + saved * 30 + stress_relief)
            continue

        value += (hp - old_hp) * (1.35 if old_hp < 12 else .65)
        value += 45 * (hp > 0 and old_hp == 0)
        value += 2 * (tick(hero) - dot)
        value += stress_relief * (4 if hero["stress"] >= 7 else 1)
        if ident in home and rank and hero["rank"]:
            goal = min(len(heroes), home[ident])
            value += 4 * (abs(hero["rank"] - goal) - abs(rank - goal))
        for token, weight in (("riposte", 3), ("dodge", 3), ("block", 2)):
            value += weight * max(0, dict(tokens).get(token, 0) - hero["tokens"].get(token, 0))
    return value


def rank_actions(board, seed, actions, evaluate, *, priority=lambda label: False):
    """Share the probe seed and stable ordering across mechanics scorers."""
    key = (seed + board["round"] * 104729 + board["current"] * 997) & 0xffffffff
    rows = []
    for action, label in actions:
        score, rule, reason = evaluate(action, label, key)
        rows.append((priority(label), (action, round(score, 3), rule, reason)))
    rows.sort(key=lambda entry: (entry[0], entry[1][1]), reverse=True)
    return [row for _, row in rows]


def rank_duel_actions(board, actions, grade):
    """Order eligible native choices, keeping their original order on a tie."""
    pending = board.get("pending_input")
    if pending is None:
        return []
    heroes = {hero["index"] for hero in board["actors"]
              if hero["team"] == "heroes" and hero["alive"] and not hero["corpse"]}
    eligible = [action for action in actions if action[1] in pending["targets"] and action[1] in heroes]
    if not eligible:
        return []
    return sorted(zip(eligible, grade(eligible), strict=True), key=lambda entry: entry[1], reverse=True)
