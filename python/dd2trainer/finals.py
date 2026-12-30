"""Terminal Resentment and Ambition tactics."""
import json
import os

from .finals_scoring import care, rank_actions, tick, unit_result

HOME = {"hellion": 1, "highwayman": 2, "jester": 3, "plague_doctor": 4}
CONFIG = "mountain_boss_lungs"
AMBITION_CONFIG = "mountain_boss_arms"


def applies(config, chapter):
    if config == AMBITION_CONFIG:
        return chapter == "arms" and os.environ.get("DD2_AMBITION_FINALS", "1") != "0"
    return config == CONFIG and chapter == "lungs" and os.environ.get("DD2_FINALS", "1") != "0"


def _lungs(foes, samples, heroes, board, name, target):
    from .bossplan import breath_need

    core = next(f for f in foes if f["id"] == "boss_lungs_core")
    i = core["index"]
    hp = core["hp"]
    late = hp <= 32 + tick(core) * 2
    pending = [h for h in heroes if h["index"] in board["queue"]
               and h["index"] != board["current"] and not h["tokens"].get("stun")]
    score = 0
    breaking = False
    for after in samples:
        ident, left, _, _, dot, _, _ = after[i]
        hit = max(0, hp - left)
        value = hit + 2.65 * max(0, dot - tick(core))
        if not ident:
            value += 100
        if late:
            value += 32 * bool(hit or dot > tick(core))
        for lung in foes:
            need = breath_need(lung)
            if not need:
                continue
            j = lung["index"]
            direct = after[j][5]
            if direct <= 0:
                continue
            breaking = True
            rear = lung["id"].endswith("back")
            follow = any(h["id"] in ("highwayman", "plague_doctor") or
                         h["id"] == "hellion" and h["rank"] == 1 or
                         not rear and h["id"] == "jester" for h in pending)
            if direct >= need:
                value += 38 + 4 * rear
            elif follow:
                value += (20 + 6 * rear) * direct / need + 5
        score += value
    score /= len(samples)
    if "fade_to_black" in name and target == i:
        score += 3
    if "the_last_laugh" in name and board["actors"][target]["id"] == "highwayman":
        score += 8
    if late and target == i:
        score += 9
    if breaking:
        return score, "vent", "按充气线估算直伤，保留后肺射程"
    return score, "core", "压核心血线，兼顾站位、持续伤害和救援"


def _boss_damage(foe, after, ticks):
    ident, left, _, _, dot, _, tokens = after[foe["index"]]
    if ident != foe["id"]:
        return foe["hp"] + 35
    hit = max(0, foe["hp"] - left)
    return hit + min(left, ticks * max(0, dot - tick(foe)))


def _bleed_profile():
    from . import load_db
    return load_db().dot_profile("skill_massive_bleed_dot")


def _bleed(hero):
    # dot_damage omits non-damaging effects. Never zip it with a different
    # length list, which could mistake horror or blight for a bleed.
    if len(hero["dots"]) == len(hero["dot_damage"]):
        return sum(d * turns for (ident, _), (d, turns) in zip(hero["dots"], hero["dot_damage"])
                   if "bleed" in ident)
    remaining = sum(turns for ident, turns in hero["dots"] if ident == "skill_massive_bleed_dot")
    return _bleed_profile()[0] * remaining if remaining else 0


def _arms(foe, samples, name, me, target, *, tempo_heroes=None):
    tempo = tempo_heroes is not None
    last = foe["id"].endswith("3")
    value = 0
    for after in samples:
        damage = _boss_damage(foe, after, 2.8 if not last else 1.9)
        if tempo and not after[foe["index"]][0]:
            # Only a terminal kill removes the actor. Earlier phases change its id.
            value += 150
            continue
        tokens = dict(after[foe["index"]][-1])
        # A consumed dodge is useful to the next attacker even on a miss.
        for token in ("dodge", "dodge_plus", "block_plus"):
            damage += 4 * max(0, foe["tokens"].get(token, 0) - tokens.get(token, 0))
        if tempo:
            support = care(tempo_heroes, after, home=HOME)
            # The last phase attacks everyone at round end. Waiting out
            # Riposte costs a damage window and does not avoid that hit.
            damage += (.05 if last and support < 0 else .55) * support
        elif last and foe["tokens"].get("riposte") and after[foe["index"]][0]:
            # Estimate all remaining bleed when comparing the risk of a counterattack.
            _, hp, _, _, dot, _, _ = after[me["index"]]
            added = max(0, dot - tick(me))
            if hp < me["hp"] and hp <= 9 + _bleed(me) + (_bleed_profile()[1] * added if added else 0):
                damage -= 9
        if last and target["team"] == "heroes" and _bleed(target):
            if after[target["index"]][4] < tick(target):
                damage += min(12 if tempo else 24, _bleed(target))
        value += damage
    value /= len(samples)
    first = foe["id"].endswith("1")
    # Blind matters most against the first phase's large front hit.
    # The multi-target attacks let our own Riposte deal off-turn damage.
    if "fade_to_black" in name:
        value += (18 if first else 9) if tempo else 6
    if "duelists_advance" in name:
        value += (18 if first or last else 12) if tempo else 5
    if "the_last_laugh" in name:
        value += 14 if tempo and target["id"] == "highwayman" else 8
    if last and tempo:
        return value, "blam", "轮末全队会受击，优先抢攻，兼顾止血和救援"
    if last:
        return value, "blam", "估算反击、失血和轮末前斩杀机会"
    return value, "arms", "消耗防御令牌，利用多动叠持续伤害"


def _compact(battle, skill, target, n, seed):
    # probe_eyes exposes the same post-skill fields without JSON. Ambition
    # reads HP changes, never the direct-damage slot needed by Resentment.
    return [[(ident, hp, stress, rank, dot, 0, tokens)
             for ident, hp, stress, rank, dot, tokens in sample]
            for sample in battle.probe_eyes(skill, target, n, seed)]


def _item(name, h):
    # Native legality already requires active bleeding on the target.
    if name == "bandages":
        return -h["hp"], "优先为血量最低的可用目标止血"
    if name == "shimmering_powder" and h["hp"] <= 12:
        return 200 - h["hp"], "潜行保护低血英雄"
    if name == "spring_water" and (h["hp"] <= 12 or h["stress"] >= 7):
        return 200 - h["hp"] + 2 * h["stress"], "泉水救急并保留技能"
    if name == "rag" and tick(h):
        return 150 + tick(h), "为承受持续伤害的队友清除致盲，保留技能"
    return -80, "保留道具"


def _samples(battle, skill, target, n, seed, *, ambition):
    samples = []
    for state, damage in battle.probe_skills(skill, target, n, seed):
        rows = []
        for actor in json.loads(state)["actors"]:
            i = actor["index"]
            # A phase change can append actors after the damage vector was allocated.
            hit = damage[i] if i < len(damage) else 0
            rows.append(unit_result(actor, hit, token_instances=ambition))
        samples.append(rows)
    return samples


def rank(battle, seed=73129, *, n=4, allowed=None, ambition=False):
    """Rank legal actions using a separate stream, without consuming battle RNG."""
    if n < 1:
        raise ValueError("至少需要一个样本")
    if not hasattr(battle, "probe_skills"):
        return []
    board = json.loads(battle.state_json())
    actors, current = board["actors"], board["current"]
    living = [a for a in actors if a["alive"] and not a["corpse"]]
    heroes = [a for a in living if a["team"] == "heroes"]
    prefix = "boss_arms_phase" if ambition else "boss_lungs_"
    foes = [a for a in living if a["team"] == "enemies" and a["id"].startswith(prefix)]
    if (current is None or actors[current] not in heroes or board.get("pending_input")
            or not (foes if ambition else any(f["id"] == "boss_lungs_core" for f in foes))):
        return []

    tempo = ambition and os.environ.get("DD2_AMBITION_TEMPO", "1") != "0"

    def evaluate(action, label, key):
        skill, target = action
        name = label.partition(" -> ")[0]
        if skill == 255:
            return -50, "pass", "没有有效技能时过牌"
        if skill >= 128:
            score, reason = _item(name.removeprefix("item:"), actors[target])
            return score, "item", reason
        if tempo:
            samples = (_compact(battle, skill, target, n, key) if hasattr(battle, "probe_eyes")
                       else _samples(battle, skill, target, n, key, ambition=True))
            return _arms(foes[0], samples, name, actors[current], actors[target], tempo_heroes=heroes)
        samples = _samples(battle, skill, target, n, key, ambition=ambition)
        support = sum(care(heroes, after, home=HOME) for after in samples) / n
        if ambition:
            value, rule, why = _arms(foes[0], samples, name, actors[current], actors[target])
            return value + .55 * support, rule, why
        value, rule, why = _lungs(foes, samples, heroes, board, name, target)
        return support + value, rule, why

    actions = ((action, label) for action, label in
               zip(battle.legal_actions(), battle.action_labels(), strict=True)
               if allowed is None or action in allowed)
    return rank_actions(board, seed, actions, evaluate,
                        priority=lambda label: label.partition(" -> ")[0] == "item:bandages")
