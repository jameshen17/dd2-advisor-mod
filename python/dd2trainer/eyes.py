"""Focused Fault only. Score legal skills on independent, pre-turn-end probes."""
import json

BODY = "boss_eyes"
LARGE, MEDIUM, SMALL = (f"boss_eyes_stalk_{size}" for size in "lms")
STAGES = {LARGE: 3, MEDIUM: 2, SMALL: 1}
HOME = {"hellion": 1, "man_at_arms": 1, "highwayman": 2, "flagellant": 2,
        "jester": 3, "plague_doctor": 4}


CONFIGS = frozenset(("mountain_boss_eyes", "mountain_boss_eyes_phase_2"))


def reserve_smoke(chapter, config, enemies, label):
    item = label.split(" -> ", 1)[0].removeprefix("item:")
    return chapter == "eyes" and item == "smoke_bomb" and (config not in CONFIGS or BODY not in enemies)


def held_item_reason(chapter, config, enemies, label):
    if reserve_smoke(chapter, config, enemies, label):
        return "eyes_supply.reserve_smoke"
    item = label.split(" -> ", 1)[0].removeprefix("item:")
    if chapter == "eyes" and config.startswith("cultist_guardian_") and item == "stimulants":
        return "eyes_supply.reserve_guardian_stimulants"
    if chapter == "eyes" and "_dungeon_" in config and item == "stimulants":
        return "eyes_lair.reserve_stimulants"
    return None


def _item(name, target, body):
    focus = target["tokens"].get("eyes_focus", 0)
    hp = target["hp"]
    if name == "smoke_bomb" and body and target["id"] == BODY and not target["tokens"].get("blind"):
        return 145, "本体尚未致盲，投烟雾弹争取两次打空并减少专注"
    if name.startswith("healing_consumable") and hp <= .30 * target["max_hp"]:
        return (175 if hp == 0 else 145 - hp), "治疗药救死门或低血队友"
    if name == "bandages" and hp < target["max_hp"]:
        return 155 - hp, "合法流血目标先止血补血，保留技能行动"
    if name == "spring_water" and (hp <= 8 or target["stress"] >= 7):
        return 160 - hp + 3 * target["stress"], "泉水救低血或高压，保留本次技能"
    if name == "shimmering_powder" and focus and (body or focus >= 2 or hp <= 10):
        return 180 + focus * 10 - hp, f"潜行清除 {focus} 层专注"
    if name == "stimulants" and target["id"] in ("hellion", "highwayman") and not target["tokens"].get("strength"):
        return 105 + (target["id"] == "hellion"), "强化主攻手，让下一击跨过血线"
    if name == "crows_feet" and not body:
        return 115, "群体流血减速，争取在眼球行动前收尾"
    if name == "otherworldly_fragment" and body:
        return 120, "给多动本体叠腐蚀和燃烧"
    return -80, "保留物资"


def _evaluate(actors, heroes, foes, after, queue, body):
    score = 0
    stage = finish = save = hp = dot = relief = 0
    for i in foes:
        enemy = actors[i]
        ident, left, _, _, tick, _ = after[i]
        old_tick = sum(d for d, turns in enemy["dot_damage"] if turns)
        if body:
            hp = enemy["hp"] - (left if ident == BODY else 0)
            dot = max(0, tick - old_tick)
            finish = int(ident != BODY or left <= tick)
            score += hp + 2.55 * dot + 100 * finish
        else:
            changed = STAGES.get(ident, 0) < STAGES[enemy["id"]]
            hit = enemy["hp"] if changed else max(0, enemy["hp"] - left)
            extra = 0 if changed else min(left, max(0, tick - old_tick))
            hp += hit
            dot += extra
            stage += int(changed)
            closing = enemy["id"] == SMALL
            urgent = i in queue and enemy["id"] != LARGE
            score += hit + .8 * extra + 5 * changed
            if changed:
                score += 13 * closing + 4 * urgent
            elif hit:
                score += 2 * closing + urgent
    for i in heroes:
        h = actors[i]
        ident, left, stress, rank, _, tokens = after[i]
        if not ident:
            score -= 100
            continue
        focus = h["tokens"].get("eyes_focus", 0)
        remaining = sum(v for k, v in tokens if k == "eyes_focus")
        score += (20 if body else 15) * (focus - remaining)
        # A marked Highwayman can counter several eye actions. Value only
        # new charges, and discount them when no enemy is tracking this hero.
        for token, value in (("dodge", 13), ("dodge_plus", 18), ("riposte", 4)):
            added = sum(v for k, v in tokens if k == token) - h["tokens"].get(token, 0)
            score += max(0, added) * value * (1 if focus else .25)
        heal = left - h["hp"]
        if heal > 0:
            save += int(h["hp"] == 0)
            # A small heal still leaves most marked targets within a single
            # nuke. A rescue buys one death check, but cannot stall the body.
            rescue = (10 if body else 48) if h["hp"] == 0 else 0
            score += rescue + heal * (.1 if body else 1.25)
        else:
            score += .6 * heal
        if h["stress"] >= 6:
            relief += h["stress"] - stress
        if ident in HOME and rank and h["rank"]:
            home = min(len(heroes), HOME[ident])
            score += 3 * (abs(h["rank"] - home) - abs(rank - home))
            if ident == "plague_doctor" and h["rank"] >= 3 > rank:
                score -= 12
    score += (1 if body else 2) * relief
    return score, stage, finish, save, hp, dot, relief


def rank(battle, seed=73129, *, n=4, allowed=None):
    """Return (action, score, rule, reason) rows. Empty means there is no ordinary Focused Fault decision."""
    if n < 1:
        raise ValueError("至少需要一个探针样本")
    board = json.loads(battle.state_json())
    actors = board["actors"]
    current = board["current"]
    if current is None or board.get("pending_input"):
        return []
    living = [a for a in actors if a["alive"] and not a["corpse"]]
    heroes = [a["index"] for a in living if a["team"] == "heroes"]
    foes = [a["index"] for a in living if a["team"] == "enemies"
            and (a["id"] in STAGES or a["id"] == BODY)]
    if not foes or current not in heroes:
        return []
    if not callable(getattr(battle, "probe_eyes", None)):
        raise ValueError("执迷打法缺少 probe_eyes 接口")
    body = any(actors[i]["id"] == BODY for i in foes)
    queue = board["queue"]
    probe_seed = (seed + board["round"] * 104729 + current * 997) & 0xffffffff
    rows = []
    for act, label in zip(battle.legal_actions(), battle.action_labels()):
        if allowed is not None and act not in allowed:
            continue
        skill, t = act
        name = label.split(" -> ")[0]
        if skill == 255:
            score, rule, why = -50, "pass", "无合适技能，过牌或执行强制行动"
        elif skill >= 128:
            score, why = _item(name.removeprefix("item:"), actors[t], body)
            rule = "item"
        else:
            samples = battle.probe_eyes(*act, n, probe_seed)
            if samples is None or len(samples) != n:
                raise ValueError("probe_eyes 未返回完整的执迷探针样本")
            values = [_evaluate(actors, heroes, foes, sample, queue, body) for sample in samples]
            score, stage, finish, save, hp, dot, relief = (sum(v) / n for v in zip(*values))
            if finish:
                rule, why = "finish", f"直伤或下一跳终结本体，样本占比 {finish:.0%}"
            elif save:
                rule, why = "rescue", "把队友拉出死门，避免下次受击直接判死"
            elif body and (hp or dot):
                rule, why = "burst", f"抢本体血量，直伤约 {hp:.1f}，每动新增持续伤害约 {dot:.1f}"
            elif stage or hp or dot:
                rule = "close" if stage else "chip"
                why = f"削眼约 {hp:.1f}，新增每跳 {dot:.1f}，平均击退 {stage:.1f} 个形态"
                if t in queue:
                    why += "，目标仍在本轮队列"
            elif relief > 0:
                rule, why = "relief", "给高压英雄减压，保住下轮行动"
            elif name.endswith("_move"):
                rule, why = "formation", "恢复前后排攻击范围"
            elif "medicine" in name or "science" in name or "redeem" in name:
                rule, why = "heal", "补血以承受下一次攻击"
            else:
                rule, why = "support", "攻击获益低，利用辅助技能过渡"
            if "duelists_advance" in name or "retribution" in name:
                why += "，用反击补伤害，已有专注时优先"
            if "razors_wit" in name or "duelists_advance" in name:
                why += "，闪避争取躲过下一击并减专注"
            if "fade_to_black" in name:
                score += 10 if body else 3
                why += "，致盲争取打空减专注"
        rows.append((act, round(score, 3), rule, why))
    return sorted(rows, key=lambda row: -row[1])


def pick(battle, scored):
    """tactical_pick adapter. The caller owns action filtering and item inventory."""
    rows = rank(battle, allowed={tuple(a) for a, _ in scored})
    if not rows:
        return None
    act, _, rule, reason = rows[0]
    return act, {}, [], {"mode": "eyes", "style": "clear", "safe": 0,
                         "candidates": len(rows), "rules": [(rule, 0.0, reason)],
                         "table": [], "eyes_ranking": rows}
