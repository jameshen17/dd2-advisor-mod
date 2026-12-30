"""The Body of Work's native duel cycle, evaluated from public battle state."""
from functools import lru_cache
import json
import os

from .finals_scoring import care, health, rank_actions, rank_duel_actions, tick, unit_result

CONFIG = "mountain_boss_body"
GOD = "boss_body_phase3"
ANGEL = "boss_body_cherub"
SPACER = "boss_body_spacer"
FAILURE = "boss_body_failure_"
SELECT = "god_face_your_failure"
ROLE = "failure_facing"
INCOMPLETE = "failure_incomplete"


def applies(config, chapter):
    return config == CONFIG and chapter == "body" and os.environ.get("DD2_COWARDICE_FINALS", "1") != "0"


def living(board, team):
    return [a for a in board["actors"] if a["team"] == team and a["alive"] and not a["corpse"]]


def _phantom_rank(hero):
    # The summon effect chooses the spacer by hero class, not enemy array order.
    return 4 if hero["id"] in {"grave_robber", "occultist", "runaway"} else 1


@lru_cache(maxsize=128)
def _ranges(db, skills, cycle, blocked=None):
    """Estimate reach without changing the battle or consuming randomness."""
    ranges = {}
    for name in skills:
        raw = db.skill_info(name)
        if not raw:
            continue
        skill = json.loads(raw)
        if skill["friendly"] or not skill["selectable"] or (blocked and blocked in skill.get("tags", ())):
            continue
        damage = sum(skill["damage"]) / 2
        effects = db.skill_profile(name)
        if effects:
            for effect in json.loads(effects)["lists"].get("target_effects", ()):
                dot = effect.get("dot_add")
                if dot:
                    damage += 1.3 * dot[3] if cycle else min(2, dot[1]) * dot[3] * .55
        for launch in skill["launch"]:
            for target in skill["target"]:
                ranges[launch, target] = max(damage, ranges.get((launch, target), 0))
    return ranges


def _damage(reach, hero, rank):
    return reach[hero["index"]].get((hero["rank"], rank), 0)


def _readiness(reach, hero, phantom_rank):
    # The chosen hero must both reach the phantom and live long enough to kill it.
    hit = _damage(reach, hero, phantom_rank)
    hp = health(hero)
    return (hp > 8 and hit > 0, hit > 0, min(max(hp, 0), 35) + 2 * hit - 2 * hero["stress"])


def _pressure(before, samples, now, heroes, reach, label):
    current = now["current"]
    duelist = next((h["index"] for h in heroes if h["tokens"].get(ROLE)), None)
    angels = [e for e in before if e["id"] == ANGEL]
    ghost = next((e for e in before if e["id"].startswith(FAILURE)), None)
    god = next((e for e in before if e["id"] == GOD), None)
    actor = now["actors"][current]
    can_duel = duelist is None and any(h["tokens"].get(INCOMPLETE) for h in heroes)
    remaining_queue = set(now.get("queue", ())) - {current}
    allies_later = [h for h in heroes if h["index"] in remaining_queue]
    spent_item = label.startswith("item:")
    scores = []
    for state in samples:
        after = state["actors"]
        if state["outcome"] == "won":
            scores.append(1000)
            continue
        score = care(heroes, [unit_result(a) for a in after], duelist=duelist)
        if spent_item:
            # Spend to prevent a death or enable the imminent duel, not for incidental gains.
            score -= 13 if not god else 7
        transformed = {e["index"] for e in before if after[e["index"]]["id"] != e["id"]}
        damage = {e["index"]: e["hp"] if e["index"] in transformed else
                  max(0, e["hp"] - after[e["index"]]["hp"]) for e in before}
        if god:
            score += damage[god["index"]] * (1.4 if god["hp"] <= 200 else .20)
            if ghost:
                victim = after[ghost["index"]]
                killed = not victim["alive"] or victim["corpse"] or victim["id"] != ghost["id"]
                score += (85 if killed else 0) + damage[ghost["index"]] * 4
                if duelist == current and after[current]["alive"] and not killed:
                    gain = _damage(reach, after[current], ghost["rank"]) - _damage(reach, actor, ghost["rank"])
                    score += gain * 3
            elif angels and can_duel:
                still = [after[e["index"]] for e in angels if after[e["index"]]["id"] == ANGEL and after[e["index"]]["alive"]]
                score += sum(damage[e["index"]] * (2.7 if e["rank"] == 4 else 2) for e in angels)
                if not still:
                    score += 80
                elif len(still) == 1 and len(angels) == 2:
                    last = still[0]
                    follow = sum(_damage(reach, after[h["index"]], last["rank"]) for h in allies_later
                                 if after[h["index"]]["alive"] and not after[h["index"]]["corpse"])
                    score += 18 if follow >= last["hp"] else -10
            elif angels:
                score += sum(damage[e["index"]] for e in angels)
            if duelist is None and not ghost and actor["tokens"].get(INCOMPLETE) and after[current]["alive"]:
                score += 1.5 * (_damage(reach, after[current], 1) - _damage(reach, actor, 1))
        else:
            # Use safe damage in the first two phases and arrive with enough HP to duel.
            score += 1.45 * sum(damage.values()) + 30 * bool(transformed)
            for enemy in before:
                if enemy["tokens"].get("torso_windup") and not after[enemy["index"]]["tokens"].get("torso_windup"):
                    score += 16
        scores.append(score)
    return sum(scores) / len(scores)


def _progress(enemy, result, turns):
    # Count only fresh ticks that still fit before a kill. An already lethal
    # tick makes another poison less valuable than hitting the other angel.
    if result[0] != enemy["id"]:
        return enemy["hp"]
    direct = max(0, enemy["hp"] - result[1])
    added = max(0, result[4] - tick(enemy))
    return direct + min(max(0, result[1] - tick(enemy)), turns * added)


def _cycle_pressure(god, foes, samples, board, heroes, reach, label):
    current = board["current"]
    duelist = next((h["index"] for h in heroes if h["tokens"].get(ROLE)), None)
    angels = [e for e in foes if e["id"] == ANGEL]
    ghost = next((e for e in foes if e["id"].startswith(FAILURE)), None)
    can_duel = any(h["tokens"].get(INCOMPLETE) for h in heroes)
    actor = board["actors"][current]
    # Charge riposte before the angel or phantom can hit back.
    prepare_riposte = (actor["id"] == "highwayman" and (angels or ghost)
                       and label.startswith("hwm_duelists_advance") and not actor["tokens"].get("riposte"))
    scores = []
    for after in samples:
        if after[god["index"]][0] != GOD:
            scores.append(1000)
            continue
        score = care(heroes, after, duelist=duelist)
        if label.startswith("item:"):
            score -= 7
        if label == "pass":
            score -= 12
        if prepare_riposte:
            score += 20
        tokens = dict(after[current][6])
        for key, weight in (("crit", 5), ("riposte", 4), ("dodge", 3), ("block", 3)):
            score += weight * max(0, tokens.get(key, 0) - actor["tokens"].get(key, 0))
        finish = god["hp"] <= 90 or not can_duel
        score += _progress(god, after[god["index"]], 1.8) * (3.5 if finish else 1)
        if ghost and not finish:
            victim = after[ghost["index"]]
            score += 6 * _progress(ghost, victim, 1.8)
            if victim[0] != ghost["id"]:
                score += 85
        elif angels and not finish:
            for angel in angels:
                victim = after[angel["index"]]
                score += (3.8 if angel["rank"] == 4 else 2.4) * _progress(angel, victim, 1.15)
                if victim[0] != ANGEL:
                    score += 65 if len(angels) == 1 else 5
        # Avoid pushing the duelist out of range. Let allies reposition to
        # cover an otherwise unreachable rear angel or enable the next duel.
        for h in heroes:
            i = h["index"]
            new = after[i][3]
            if not after[i][0] or new == h["rank"]:
                continue
            target = ghost["rank"] if ghost and i == duelist else _phantom_rank(h)
            weight = 4 if i == duelist else 1 if h["tokens"].get(INCOMPLETE) else 0
            score += weight * (reach[i].get((new, target), 0) - reach[i].get((h["rank"], target), 0))
            if angels:
                score += 1.3 * (reach[i].get((new, 4), 0) - reach[i].get((h["rank"], 4), 0))
        scores.append(score)
    return sum(scores) / len(scores)


def rank(battle, db, board, actions, seed):
    heroes = living(board, "heroes")
    foes = living(board, "enemies")
    god = next((e for e in foes if e["id"] == GOD), None)
    cycle = os.environ.get("DD2_COWARDICE_CYCLE", "1") != "0"
    reach = {h["index"]: _ranges(db, tuple(h["skills"]), cycle) for h in heroes}
    by_index = {h["index"]: h for h in heroes}
    pending = board.get("pending_input")
    if pending and pending["skill"] == SELECT:
        phantom_rank = next((e["rank"] for e in foes if e["id"] == SPACER), 1)
        def grade(eligible):
            for action in eligible:
                hero = by_index[action[1]]
                if cycle:
                    block = next((tag for tag in ("melee", "ranged")
                                  if hero["tokens"].get("god_lock_" + tag)), None)
                    reach[action[1]] = _ranges(db, tuple(hero["skills"]), True, block)
                yield _readiness(reach, hero, _phantom_rank(hero) if cycle else phantom_rank)

        choices = rank_duel_actions(board, actions, grade)
        return [(action, score[-1], "duel_choice", "优先推荐能从当前阵位打到幻影且有血量余量的英雄")
                for action, score in choices]
    if pending or board["current"] not in by_index or not hasattr(battle, "probe_states"):
        return []

    for action, label in actions.items():
        if label.startswith("failure_ult_"):
            return [(action, 1000, "exultation", "用决斗奖励打击首领，并恢复决斗者")]
    active_foes = [e for e in foes if e["id"] != SPACER]
    stage = ("phantom", "优先击杀幻影，其他英雄保护决斗者") if any(e["id"].startswith(FAILURE) for e in foes) else (
        ("cherubs", "优先清后排天使，争取同一轮打开决斗窗口") if any(e["id"] == ANGEL for e in foes) else (
        "reserve", "压低首领血量，保留能用于决斗的血量和道具"))

    def evaluate(action, label, key):
        if label.startswith("item:"):
            samples = []
            for sample in range(3):
                branch = battle.copy()
                branch.reseed(key + sample * 7919 + 1)
                branch.step(*action)
                samples.append(json.loads(branch.state_json()))
        elif cycle and god and action[0] < 128 and hasattr(battle, "probe_eyes"):
            # Compact skill samples are pre-turn-end. Passes and items still require
            # the full transition, including the actor's HP and stress settlement.
            samples = [[(name, hp, stress, rank, dot, 0, tokens)
                        for name, hp, stress, rank, dot, tokens in sample]
                       for sample in battle.probe_eyes(*action, 3, key)]
            return _cycle_pressure(god, active_foes, samples, board, heroes, reach, label), *stage
        else:
            samples = [json.loads(s) for s in battle.probe_states(*action, 3, key)]
        if cycle and god:
            rows = [[unit_result(a) for a in s["actors"]] for s in samples]
            score = _cycle_pressure(god, active_foes, rows, board, heroes, reach, label)
        else:
            score = _pressure(active_foes, samples, board, heroes, reach, label)
        return score, *stage

    return rank_actions(board, seed, actions.items(), evaluate)
