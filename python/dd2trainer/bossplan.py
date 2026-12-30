"""Derive targeting priorities from local skill data and score the resulting actions."""

from __future__ import annotations

import hashlib
import json
import math
import os
from . import _sim
from dataclasses import dataclass, field
from functools import lru_cache

KEEP_W = 7.0        # a kept unit alive at full hp is worth more than a hero's death's door (2.5)
FOCUS_W = 4.0       # same scale as the heuristic's enemy hp fraction (-4)
STAGE_W = (0.3, 1.0, 2.2)   # forced-token chain stages (the last one = the forced skill)
SCALE = 4.0
B_KEEP = -0.04      # rule bonuses (party-state units, like tactics.py)
B_FOCUS = 0.02
B_RETRACT = float(os.environ.get("DD2_B_RETRACT", 0.04))
B_DOT = 0.01
BREAK_W = 1.5       # a breakable boss token (lung breath: the next exhale hits all four heroes)
B_BREAK = 0.05      # rule bonus for a hit that breaks it (x probability); a weak poke on it: -B_BREAK / 2


BOSS_TAGS = ("biome_boss", "end_boss")


def enabled() -> bool:
    return os.environ.get("DD2_BOSS", "1") != "0"


def general_splash_on() -> bool:
    """Count measured splash damage when scoring hits on the root."""
    return os.environ.get("DD2_GENERAL_SPLASH", "1") != "0"


@dataclass
class BossTactic:
    key: str                       # main boss class id
    label: str                     # Chinese name
    spec: dict                     # for Battle.set_tactic
    lines: list[str] = field(default_factory=list)
    # unit class -> (hero tokens it retracts when hit, its own token, limit): the taproot
    retract_on_hit: dict = field(default_factory=dict)
    keep_reason: dict = field(default_factory=dict)    # class -> why it is kept alive
    focus_reason: str = ""
    dot_pref: dict = field(default_factory=dict)       # DoT kind -> preference on the focus target (+ / -)
    # monster token -> fraction of the holder's max hp one hit must take to remove it (lung breath)
    break_tokens: dict = field(default_factory=dict)

    def spec_json(self) -> str:
        return json.dumps({part: {k: v * SCALE for k, v in m.items()} for part, m in self.spec.items()})

    def as_dict(self) -> dict:
        return {"key": self.key, "label": self.label, "spec": self.spec, "lines": self.lines}


def cn(actor_id: str) -> str:
    from .catalogue import load_localization

    try:
        locale = load_localization()
        return locale.actor_name(actor_id) or locale.text(f"actor_name_{actor_id}") or actor_id
    except OSError:
        return actor_id


# Additional priorities for encounters with competing objectives.
EXPLICIT = {
    "cultist_exemplar": {
        "lines": ['预留余力应对强制技和援兵。'],
    },
    # Reward relieving entanglement and avoid hits that hasten retaliation.
    "lost_battalion_boss_dreaming_general": {
        "retract_on_hit": {"lost_battalion_boss_taproot": (("taproot_tangle_b", "taproot_tangle_c"), "taproot")},
        "lines": ['根须威胁队友时才考虑打主根，同时留意将军的反击。'],
    },
    "plague_eater_harvest_table": {
        "hero_tokens": {"harvest_hunger": 1.0},
        "dot_pref": {"bleed": 1.0, "blight": -1.0},
        "keep_switch": ("DD2_HARVEST_KEEP_MEAT", {"plague_eater_harvest_fetid_meat": 1.0, "plague_eater_harvest_putrid_meat": 1.0}),
        "lines": ['让残血或高压的英雄避开餐桌前方，把伤害留给餐桌。'],
    },
    "boss_brain_lock_health": {
        "focus": {"boss_brain_lock_melee": 4.0, "boss_brain_lock_ranged": 2.5, "boss_brain_lock_stress": 2.5, "boss_brain_lock_health": 2.0},
        "lines": ['优先处理对队伍威胁最大的锁，最后处理能帮助其他锁的生命锁。'],
    },
}


def _levi_hand_focus() -> bool:
    import os

    return os.environ.get("DD2_LEVI_HAND_FOCUS", "0") == "1"


EXPLICIT["coastal_boss_leviathan"] = {
    "focus": {"coastal_boss_leviathan": 4.0, **({"coastal_boss_leviathan_hand": 4.0} if _levi_hand_focus() else {})},
    "focus_reason": '有人被俘时，权衡救人和结束战斗两种选择。',
    "lines": ['有人被俘时，权衡救人和结束战斗两种选择。'],
}
EXPLICIT["boss_lungs_core"] = {
    "focus": {"boss_lungs_core": 4.0},
    "focus_reason": '优先解除即将引发群攻的充气，其余伤害给核心。',
    "lines": ['优先解除即将引发群攻的充气，其余伤害给核心。'],
}


EYES_STALKS = ("boss_eyes_stalk_l", "boss_eyes_stalk_m", "boss_eyes_stalk_s")
EYES_FOCUS = {"eyes_focus": 5.0}
EXPLICIT["boss_eyes"] = {
    "hero_tokens": EYES_FOCUS,
    "lines": ['优先保护专注层数最高的英雄，争取让攻击打空。'],
}
for stalk in EYES_STALKS:
    EXPLICIT[stalk] = {
        "focus": dict(zip(EYES_STALKS, (2.0, 3.0, 4.0))),
        "focus_reason": '优先处理威胁最高的眼球，保护被专注的英雄。',
        "hero_tokens": EYES_FOCUS,
        "lines": ['优先处理威胁最高的眼球，保护被专注的英雄。'],
    }


GUARDIAN = {
    "cultist_deacon": {
        "needs": "cultist_altar",
        "focus": {"cultist_altar": 4.0, "cultist_herald": 2.0, "cultist_cherub": 2.0},
        "focus_reason": '先清理给首领提供支援的敌人，再打首领。',
        "lines": ['先清理给首领提供支援的敌人，再打首领。'],
    },
}
GUARDIAN["cultist_cardinal"] = dict(
    GUARDIAN["cultist_deacon"],
    focus_reason="优先移除支援敌人。")


def _profile(db, sid: str) -> dict:
    try:
        return json.loads(db.skill_profile(sid) or "{}")
    except Exception:  # noqa: BLE001
        return {}


def _actor(db, aid: str) -> dict:
    try:
        return json.loads(db.actor_info(aid) or "{}")
    except Exception:  # noqa: BLE001
        return {}


def _token(db, tid: str) -> dict:
    try:
        return json.loads(db.token_info(tid) or "{}")
    except Exception:  # noqa: BLE001
        return {}


def _tokens_added(prof: dict) -> list[str]:
    out = []
    for lst in (prof.get("lists") or {}).values():
        for e in lst:
            if e.get("token_add"):
                out.append(e["token_add"][0])
    return out


def _chain(db, tok: str) -> list[str]:
    """Stages of a `replace` chain starting at `tok` (a -> b -> c), first stage first."""
    stages = [tok]
    info = _token(db, tok)
    nxt = dict((x, y) for x, y in info.get("replace") or [])
    cur = tok
    while cur in nxt and nxt[cur] not in stages:
        cur = nxt[cur]
        stages.append(cur)
    return stages


def derive(db, enemy_ids: list[str]) -> BossTactic | None:
    """The boss tactic for a line-up (None when no enemy is a boss)."""
    if not enabled():
        return None
    infos = {e: _actor(db, e) for e in dict.fromkeys(enemy_ids)}
    bosses = [e for e, a in infos.items() if "boss" in (a.get("tags") or [])]
    # An enemy tagged as a boss may still be a support unit in a normal encounter.
    if not bosses:
        return None
    if not any(t in (a.get("tags") or []) for a in infos.values() for t in BOSS_TAGS):
        return _guardian(infos, bosses)
    # The main boss: the biggest boss unit that takes damage.
    real = [e for e in bosses if not infos[e].get("healthless")] or bosses
    main = max(real, key=lambda e: infos[e].get("hp", 0))
    exp = next((EXPLICIT[e] for e in enemy_ids if e in EXPLICIT), {})
    if any(e.startswith("boss_brain_lock_") for e in bosses):
        exp = EXPLICIT["boss_brain_lock_health"]
    spec: dict = {"keep": {}, "focus": {}, "hero_tokens": {}, "enemy_tokens": {}}
    t = BossTactic(main, cn(main), spec)
    lines = t.lines
    # --- keep alive: a boss skill unlocked when no monster has tag T
    for b in bosses:
        for sid in infos[b].get("skills") or []:
            prof = _profile(db, sid)
            for c in prof.get("conditions") or []:
                if c.get("kind") == "tag" and c.get("actor") == "Monsters" and c.get("number") == 0 and c.get("cmp") in ("Eq", "Le") and not c.get("inverse"):
                    tag = c["string"]
                    # units with the tag now, and the classes boss skills turn them into
                    # (the librarian's page burner: stack l -> m -> s)
                    pool = dict(infos)
                    for b2 in bosses:
                        for sid2 in infos[b2].get("skills") or []:
                            for lst in (_profile(db, sid2).get("lists") or {}).values():
                                for e2 in lst:
                                    if e2.get("change_class") and e2["change_class"] not in pool:
                                        pool[e2["change_class"]] = _actor(db, e2["change_class"])
                    kept = [e for e, a in pool.items() if tag in (a.get("tags") or [])]
                    what = ""
                    for lst in (prof.get("lists") or {}).values():
                        for e in lst:
                            if e.get("change_class"):
                                what = f"，变身成 {cn(e['change_class'])}"
                    for e in kept:
                        spec["keep"][e] = KEEP_W
                        t.keep_reason[e] = f"{cn(b)} 的 {sid} 要等场上没有 {tag} 才能用{what}"
                    if kept:
                        lines.append(f"不要打 {'、'.join(cn(e) for e in kept)}：{cn(b)} 的“{sid}”要等场上一个 {tag} 都没有才能用{what}。"
                                     "打掉它们只会让 Boss 提前进入最危险的阶段，它自己也会慢慢烧掉。")
    # --- healthless units chained to the boss
    for e, a in infos.items():
        if a.get("healthless"):
            chained = [x for x in a.get("dies_with") or [] if x in infos]
            lines.append(f"{cn(e)} 不会掉血（无血量单位），伤害打在它身上是浪费"
                         + (f"；打倒 {'、'.join(cn(x) for x in chained)}，它会跟着死，战斗结束。" if chained else "。"))
    # --- forced token chains on heroes
    seen = set()
    for b in bosses:
        for sid in infos[b].get("skills") or []:
            for tok in _tokens_added(_profile(db, sid)):
                if tok in seen:
                    continue
                stages = _chain(db, tok)
                last = _token(db, stages[-1])
                if len(stages) >= 2 and last.get("forced_skill"):
                    seen.update(stages)
                    for i, s in enumerate(stages):
                        spec["hero_tokens"][s] = STAGE_W[min(i, len(STAGE_W) - 1)] if len(stages) <= 3 else 2.2 * (i + 1) / len(stages)
                    buffs = last.get("ext_buffs") or []
                    lines.append(f"{cn(b)} 的“{sid}”给英雄叠 {' → '.join(stages)}；到 {stages[-1]} 时这名英雄只能对自己用强制技能“{last['forced_skill']}”，"
                                 f"白丢一回合{('，还带 ' + '、'.join(buffs)) if buffs else ''}。按层数扣分，越高越要处理。")
    # --- death's door armor / all-heroes AoE
    for b in bosses:
        for sid in infos[b].get("skills") or []:
            prof = _profile(db, sid)
            if prof.get("all_targets_conditions") and prof.get("forced"):
                conds = "、".join(c["string"] for c in prof["all_targets_conditions"])
                lines.append(f"当所有英雄都满足 {conds} 时，{cn(b)} 强制放“{sid}”（群攻）。别让全队同时进入这个状态。")
        # breakable tokens: put on a monster by a boss skill, removed by one big enough hit
        for sid in infos[b].get("skills") or []:
            prof = _profile(db, sid)
            for lst in (prof.get("lists") or {}).values():
                for e in lst:
                    if not e.get("token_add"):
                        continue
                    tok = e["token_add"][0]
                    pct = float(_token(db, tok).get("remove_damage_pct") or 0.0)
                    if pct > 0 and tok not in t.break_tokens:
                        t.break_tokens[tok] = pct
                        spec["enemy_tokens"][tok] = BREAK_W
                        lines.append(f"{cn(b)} 的“{sid}”给自己一方加 {tok}；施加后累计伤害达到该单位最大生命的 {pct:.0%} 时可移除。")
        armor = sum(n for tok, n in infos[b].get("spawn_tokens") or [] if tok == "deaths_door_armor")
        if armor:
            lines.append(f"{cn(b)} 血量打空后还有 {armor} 层死门护甲：每挨一下掉一层，要多打 {armor} 下才倒。")
    # --- focus
    if exp.get("focus"):
        spec["focus"].update(exp["focus"])
        t.focus_reason = exp.get("focus_reason", "")
    else:
        spec["focus"][main] = FOCUS_W
        ig = main + "_ignited"
        if _actor(db, ig):
            spec["focus"][ig] = FOCUS_W
        t.focus_reason = f"集火 {cn(main)}：打倒它就赢" + ("（其余单位会跟着死或不必击杀）" if spec["keep"] or any(a.get("healthless") for a in infos.values()) else "")
    sw = exp.get("keep_switch")
    if sw and os.environ.get(sw[0], "1") != "0":
        for c, w in sw[1].items():
            spec["keep"][c] = w * KEEP_W
            t.keep_reason[c] = "打它不划算：它跟着餐桌一起死，伤害全给餐桌"
    spec["enemy_tokens"].update(exp.get("enemy_tokens") or {})
    spec["hero_tokens"].update(exp.get("hero_tokens") or {})
    t.dot_pref = dict(exp.get("dot_pref") or {})
    for unit, (effects, token) in exp.get("retract_on_hit", {}).items():
        limit = _token(db, token).get("limit")
        if type(limit) is not int or limit <= 0:
            raise ValueError("状态资料不完整，无法读取根须层数上限")
        t.retract_on_hit[unit] = (effects, token, limit)
    lines.extend(exp.get("lines") or [])
    if main.startswith("boss_brain_lock_"):
        t.focus_reason = "按当前队伍有效输出和救援消除优先封锁。评估治疗锁死亡给其它锁的回血。"
        t.lines[:] = ["轮初封锁持续到轮末。剩两锁时同一把可连续激活。保留另一伤害类别及道具救援。"]
    elif main.startswith("boss_arms_phase"):
        spec["focus"].update({f"boss_arms_phase{phase}": FOCUS_W for phase in (1, 2, 3)})
        spec["hero_tokens"].update({"torso_target": 2.0, "combo": 1.0})
        spec["enemy_tokens"].update({"block_plus": .5, "riposte": 1.25})
        t.lines.append("一相去格挡并准备复位，二相保护标记者，三相在轮末攻击前优先清流血。")
    elif main.startswith("boss_body_phase"):
        spec["keep"].pop("boss_body_cherub", None)
        t.keep_reason.pop("boss_body_cherub", None)
        spec["focus"].update({f"boss_body_phase{phase}": FOCUS_W for phase in (1, 2, 3)})
        spec["focus"].update({name: 3.0 for name in infos if name.startswith("boss_body_failure_")})
        spec["focus"]["boss_body_cherub"] = 1.5
        spec["enemy_tokens"]["torso_windup"] = BREAK_W
        t.lines.append("躯干蓄力时比较击破与直接转相。神阶段在同一窗口清两只天使，选择能从当前位置独立处理幻影的英雄。")
    if t.focus_reason:
        lines.insert(0, t.focus_reason)
    return t


def guardian_enabled() -> bool:
    return os.environ.get("DD2_GUARDIAN", "0") == "1"


def _guardian(infos: dict, bosses: list[str]) -> BossTactic | None:
    """Explicit region-guardian tactic (GUARDIAN) when enabled and the line-up matches."""
    if not guardian_enabled():
        return None
    for b in bosses:
        g = GUARDIAN.get(b)
        if g is None or (g.get("needs") and g["needs"] not in infos):
            continue
        spec = {"keep": {}, "focus": {k: v for k, v in g["focus"].items() if k in infos}, "hero_tokens": {}, "enemy_tokens": {}}
        t = BossTactic(b, cn(b), spec, focus_reason=g["focus_reason"])
        t.lines = [g["focus_reason"], *g["lines"]]
        return t
    return None


def for_snapshot(db, snapshot: dict) -> BossTactic | None:
    return for_lineup(db, [u["id"] for u in snapshot.get("enemies") or []])


@lru_cache(maxsize=128)
def _lineup_tactic(db, enemies: tuple[str, ...]) -> BossTactic | None:
    return derive(db, list(enemies))


def for_lineup(db, enemies) -> BossTactic | None:
    return _lineup_tactic(db, tuple(enemies)) if enabled() else None


def chapter_candidates(db, battle, tactic, scored):
    """Apply chapter-specific constraints before the normal tactical search."""
    if not scored or tactic is None or not tactic.key.startswith(
            ("boss_brain_lock_", "boss_lungs_core", "boss_arms_phase", "boss_body_phase")):
        return scored
    board = json.loads(battle.state_json())
    current = board["current"]
    if current is None or board.get("pending_input"):
        return scored
    actors = board["actors"]
    hero = actors[current]
    labels = dict(zip(battle.legal_actions(), battle.action_labels()))
    skill_types = {}
    if tactic.key.startswith("boss_brain_lock_"):
        for actor in actors:
            if actor["alive"] and actor["team"] == "heroes":
                tags = set()
                for skill in actor["skills"]:
                    tags.update(json.loads(db.skill_info(skill) or "{}").get("tags", ()))
                for tag in tags:
                    skill_types[tag] = skill_types.get(tag, 0) + 1
    candidates = []
    for action, score in scored:
        skill = labels.get(action, "").partition(" -> ")[0]
        info = json.loads(db.skill_info(skill) or "{}")
        target = actors[action[1]] if action[1] < len(actors) else None
        if not info or not target or info["friendly"] or target["team"] != "enemies":
            candidates.append((action, score))
            continue
        ident = target["id"]
        if not info["multi"]:
            if ident in LUNG_IDS and not breath_need(target):
                continue
            if ident.startswith("boss_body_failure_") and hero["tokens"].get("failure_support"):
                continue
        if ident.startswith("boss_brain_lock_"):
            category = {"health": "heal", "stress": "stress_heal"}.get(
                ident.rsplit("_", 1)[-1], ident.rsplit("_", 1)[-1])
            score += .2 * skill_types.get(category, 0)
        if ident == "boss_arms_phase3" and target["tokens"].get("riposte") and hero["deaths_door"]:
            score -= 1.5
        candidates.append((action, score))
    return candidates or scored


def choose_failure_hero(battle, weights, seed, *, samples=8, allowed_actions=None):
    """Compare the native candidates by continuing each possible duel through the fight."""
    board = json.loads(battle.state_json())
    if not board.get("pending_input"):
        return None
    from .finals_scoring import rank_duel_actions

    stats = {}

    def grade(actions):
        scores = dict(battle.heuristic_scores(weights, samples=2, seed=seed))
        rows = battle.rollouts(actions, weights, n=samples, seed=seed, threads=1)
        stats.update(zip(actions, rows, strict=True))
        for action, row in stats.items():
            yield (row["win"], row["clean"], -row["deaths"],
                   scores[action], board["actors"][action[1]]["hp"])

    legal = [action for action in battle.legal_actions()
             if allowed_actions is None or action in allowed_actions]
    choices = rank_duel_actions(board, legal, grade)
    if choices:
        action = choices[0][0]
        return action, stats[action]
    return None


def apply(battle, tactic: BossTactic | None) -> None:
    warnings = battle.set_tactic(tactic.spec_json() if tactic is not None else None)
    if warnings:
        raise ValueError("invalid boss tactic: " + ", ".join(warnings))


def tactic_record(tactic: BossTactic | None) -> dict | None:
    if tactic is None:
        return None
    return spec_record(tactic.key, tactic.spec_json())


def spec_record(key: str, raw: str) -> dict:
    spec = json.dumps(json.loads(raw), sort_keys=True, separators=(",", ":"))
    return {"key": key, "sha256": hashlib.sha256(spec.encode()).hexdigest()}


def live_enemy_ids(state: dict) -> list[str]:
    return [a["id"] for a in state["actors"] if a["team"] == "enemies" and a["alive"] and not a["corpse"]]


def configure(battle, db, *, state: dict | None = None, enemies: list[str] | None = None) -> BossTactic | None:
    """Install the canonical tactic for the playable lineup and known successor classes."""
    if enemies is None:
        enemies = live_enemy_ids(state if state is not None else json.loads(battle.state_json()))
    tactic = for_lineup(db, enemies)
    apply(battle, tactic)
    if not enabled() or not hasattr(battle, "set_phase_tactics"):
        return tactic

    replacements = {}
    for enemy in enemies:
        if enemy in EYES_STALKS:
            replacements["boss_eyes"] = ["boss_eyes"]
        if enemy.startswith(("boss_arms_phase", "boss_body_phase")):
            for phase in (2, 3):
                cls = enemy[:-1] + str(phase)
                replacements[cls] = [cls]
        if enemy == "fanatic_librarian":
            replacements["fanatic_librarian_ignited"] = [
                "fanatic_librarian_ignited" if name == enemy else name for name in enemies]
    variants = {}
    for key, lineup in replacements.items():
        if key in enemies:
            continue
        successor = for_lineup(db, lineup)
        if successor is not None:
            variants[key] = successor.spec_json()
    if variants:
        warnings = battle.set_phase_tactics(variants)
        if warnings:
            raise ValueError("invalid successor boss tactic: " + ", ".join(warnings))
    return tactic


def summary_cn(t: BossTactic) -> str:
    L = [f"Boss 战法：{t.label}"]
    for x in t.lines:
        L.append(f"  - {x}")
    sp = t.spec
    if sp["focus"]:
        L.append("  集火权重：" + "、".join(f"{cn(k)} {v:g}" for k, v in sorted(sp["focus"].items(), key=lambda kv: -kv[1])))
    if sp["keep"]:
        L.append("  保留（不打）：" + "、".join(cn(k) for k in sp["keep"]))
    if sp["hero_tokens"]:
        L.append("  英雄身上的坏代币：" + "、".join(f"{k} {v:g}" for k, v in sp["hero_tokens"].items()))
    if sp["enemy_tokens"]:
        L.append("  敌人身上的危险代币：" + "、".join(f"{k} {v:g}" for k, v in sp["enemy_tokens"].items()))
    return "\n".join(L)


# Avoid hastening the table's frontline attack or exposing vulnerable heroes to it.
HARVEST_TABLE = "plague_eater_harvest_table"
B_HARVEST_PULL = 0.08    # x ranks pulled (mean of the probes): one rank = Cruel Harvest a turn earlier
B_HARVEST_POS = 0.04
B_HARVEST_ADV = 0.015
HARVEST_WORN_HP = 0.6
HARVEST_WORN_STRESS = 5


def harvest_pos_on() -> bool:
    return os.environ.get("DD2_HARVEST_POS", "1") != "0"


def _harvest_hits(st: dict, act, eff: dict) -> list:
    from .tactics import Hit

    hits = []
    actors = st["actors"]
    tab = next((i for i, a in enumerate(actors) if a["id"] == HARVEST_TABLE and a["alive"] and not a["corpse"]), None)
    if tab is None:
        return hits
    cur = st.get("current")
    if not isinstance(cur, int) or not (0 <= cur < len(actors)) or actors[cur]["team"] != "heroes":
        return hits
    r0 = actors[tab]["rank"]
    et = eff.get(tab) or {}
    r1 = et.get("rank") or r0
    if r1 < r0 - 0.1 and et.get("killed", 0) < 0.5:
        # from rank 2 the pull puts it at rank 1 now: Cruel Harvest on its very next action (x2)
        hits.append(Hit("boss_harvest_pull", -B_HARVEST_PULL * min(1.0, r0 - r1) * (2.0 if r0 <= 2 else 1.0),
                        f"别把餐桌往前拉（{r0} → {r1:.1f} 号位）：避免它提前攻击前排"))
    if min(r0, r1) > 2.0:
        return hits
    # only the acting hero and a hero target (a swap): the probes' other heroes shift by noise
    who = {j for j in (cur, act[1]) if isinstance(j, int) and 0 <= j < len(actors)}
    for j in sorted(who):
        a = actors[j]
        if a["team"] != "heroes" or not a["alive"] or a["corpse"] or j not in eff:
            continue
        h0 = a["rank"]
        h1 = eff[j].get("rank") or h0
        if abs(h1 - h0) < 0.5:
            continue
        hpf = a["hp"] / max(1, a.get("max_hp") or a["hp"] or 1)
        worn = hpf < HARVEST_WORN_HP or a["stress"] >= HARVEST_WORN_STRESS
        into = h0 > 2 and h1 <= 2.25
        out = h0 <= 2 and h1 > 2.25
        why = f"{a['id']} 血 {hpf:.0%} 压 {a['stress']:g}"
        if worn and into:
            hits.append(Hit("boss_harvest_pos", -B_HARVEST_POS, f"餐桌在 {min(r0, r1):.0f} 号位、马上能“活吞”：{why}，别进 1、2 号位"))
        elif worn and out:
            hits.append(Hit("boss_harvest_pos", B_HARVEST_POS, f"餐桌在 {min(r0, r1):.0f} 号位、马上能“活吞”：{why}，退出 1、2 号位"))
        elif into or (h1 < h0 and h1 <= 2.25):
            hits.append(Hit("boss_harvest_adv", -B_HARVEST_ADV, f"餐桌快到 1 号位：{a['id']} 往前站会挨“活吞”"))
    return hits


def boss_hits(t: BossTactic, st: dict, act, eff: dict, card) -> list:
    """Per-step boss rules for one action of the current hero: [Hit]. `eff` is the measured
    effect (`tactics.measure`), `card` the skill card."""
    from .tactics import Hit

    sk, tgt = act
    hits = []
    actors = st["actors"]
    if t.key == HARVEST_TABLE and harvest_pos_on():
        hits += _harvest_hits(st, act, eff)   # moves too (no card): from the measured ranks
    if tgt >= len(actors) or card is None:
        return hits
    tu = actors[tgt]
    offensive = tu["team"] == "enemies" and not card.friendly
    if not offensive:
        return hits
    e = eff.get(tgt, {})
    hurt = e.get("dhp", 0) < 0 or e.get("killed", 0) > 0
    # keep alive (also counts AoE splash on kept units)
    for j, ej in eff.items():
        a = actors[j]
        if a["team"] == "enemies" and a["id"] in t.spec["keep"] and (ej.get("dhp", 0) < 0 or ej.get("killed", 0) > 0):
            hits.append(Hit("boss_keep", B_KEEP * (1.0 + ej.get("killed", 0)), f"不要打 {cn(a['id'])}：{t.keep_reason.get(a['id'], '保留')}"))
    if tu["id"] in t.spec["focus"] and hurt:
        w = t.spec["focus"][tu["id"]] / max(t.spec["focus"].values())
        hits.append(Hit("boss_focus", B_FOCUS * w, f"Boss 战法：{t.focus_reason or '集火 ' + cn(tu['id'])}"))
    if tu["id"] in t.spec["focus"] and t.dot_pref and card.dots:
        names = {"bleed": "流血", "blight": "腐蚀", "burn": "燃烧"}
        for kind in card.dots:
            w = t.dot_pref.get(kind, 0.0)
            if w:
                good = w > 0
                hits.append(Hit("boss_dot", B_DOT * w, f"{cn(tu['id'])}{'怕' if good else '抗'}{names.get(kind, kind)}："
                                f"{'优先用' if good else '少用'}{names.get(kind, kind)}打它"))
    for tok, pct in t.break_tokens.items():
        if not tu["tokens"].get(tok):
            continue
        need = pct * max(1, tu.get("max_hp") or 1)
        p = (e.get("lost") or {}).get(tok, 0.0)
        if p > 0:
            hits.append(Hit("boss_break", B_BREAK * p, f"打散 {cn(tu['id'])} 的 {tok}（累计 ≥ {need:.0f} 伤害，成功率约 {p:.0%}）：这回合少挨一次全队的摧破之息"))
        elif hurt:
            part = min(1.0, -e.get("dhp", 0.0) / max(1.0, need))
            hits.append(Hit("boss_break", B_BREAK * 0.4 * part, f"打 {cn(tu['id'])} 攒破气伤害（共需 {need:.0f}，这一下约 {-e.get('dhp', 0.0):.0f}）"))
    rt = tu if tu["id"] in t.retract_on_hit else None
    if rt is None and general_splash_on():
        # An area attack can affect the root while targeting a different enemy.
        for j, ej in eff.items():
            a = actors[j]
            if a["team"] == "enemies" and a["id"] in t.retract_on_hit and ej.get("tokens", {}).get(t.retract_on_hit[a["id"]][1], 0) > 0.5:
                rt = a
                break
    if rt is not None:
        tu = rt
        toks, own, limit = t.retract_on_hit[tu["id"]]
        tangled = [h for h in actors if h["team"] == "heroes" and h["alive"] and not h["corpse"] and any(h["tokens"].get(x) for x in toks)]
        roots = tu["tokens"].get(own, 0)
        if roots >= limit - 1:
            hits.append(Hit("boss_retract", -B_RETRACT, f"{cn(tu['id'])} 已有 {roots} 个根，再打会让将军放“醒来的死者”，先别打"))
        elif tangled:
            names = "、".join(h["id"] for h in tangled)
            hits.append(Hit("boss_retract", B_RETRACT * min(1.0, len(tangled) / 2),
                            f"打 {cn(tu['id'])}：{names} 身上有第二 / 三层根须，主根受击会退掉一名英雄的根须并清掉勒颈（现有 {roots}/{limit} 个根）"))
        else:
            hits.append(Hit("boss_retract", -B_RETRACT * 0.5, f"没人被根须缠到第二层，打 {cn(tu['id'])} 只会攒根"))
    return hits


# When win estimates are tied, compare the damage needed to interrupt each breath.
LUNGS_CORE = "boss_lungs_core"
LUNG_IDS = ("boss_lungs_front", "boss_lungs_back")
BREATH = "lung_inflate"
LOW_HP = 0.40
HIGH_STRESS = 5
SURE_BREAK = 0.6     # a break at least this likely beats healing / relief
# Avoid advancing the jester at the expense of the back-rank attacker.
LUNGS_AVOID = ("jes_solo",)


# Reserve a rear attacker when the party must interrupt both lungs.
SPLIT_W = 25.0       # leave the back lung to its breaker / the breaker on its own lung


def lungs_split_on() -> bool:
    return os.environ.get("DD2_LUNGS_SPLIT", "0") == "1"


def back_breaker(actors: list[dict], back: dict, who=None) -> int | None:
    """Index of the living hero (among `who`: indices, None = all) with the most max damage on the
    back lung from its current rank."""
    from . import load_db
    from .combat_policy import knowledge

    k = knowledge(load_db())
    best, bd = None, 0.0
    for h in actors:
        if h["team"] != "heroes" or not h["alive"] or h["corpse"] or not h["rank"] or (who is not None and h["index"] not in who):
            continue
        for sid in h.get("skills") or []:
            c = k.skill(sid)
            if c is None or c.friendly or h["rank"] not in (c.launch or ()) or back["rank"] not in (c.target or ()):
                continue
            d = max(c.dmg or (0, 0))
            if d > bd:
                best, bd = h["index"], d
    return best


def is_lungs(t: BossTactic | None) -> bool:
    return t is not None and t.key == LUNGS_CORE


def exhale_bounds(db, breaths):
    """Read base damage and require a valid conditional bonus."""
    if not breaths:
        return None
    skill = "lungs_core_exhale"
    try:
        low, high = json.loads(db.skill_info(skill))["damage"]
        if not (0 < low <= high and math.isfinite(high)):
            raise ValueError
        buff, = json.loads(db.skill_profile(skill))["damage_buffs"]
        condition = buff["condition"]
        bonus = buff["bonus"]
        if (condition["kind"] != "token_amount" or condition["actor"] != "Monsters"
                or condition["string"] != BREATH or condition["cmp"] != "Eq"
                or condition["inverse"] is not False or condition["number"] != len(LUNG_IDS)
                or not math.isfinite(bonus) or bonus <= 0):
            raise ValueError
        extra = bonus if breaths == condition["number"] else 0
        return math.floor(low + extra), math.ceil(high + extra)
    except (AttributeError, KeyError, TypeError, ValueError, OverflowError) as error:
        raise ValueError("状态资料不完整，无法读取吐息伤害或加成") from error


def breath_need(a: dict) -> float:
    """Return remaining interrupt damage for a live, inflated lung."""
    if a["team"] != "enemies" or a["id"] not in LUNG_IDS or not a["alive"] or a["corpse"]:
        return 0.0
    if not (a.get("tokens") or {}).get(BREATH):
        return 0.0
    try:
        maximum = a["max_hp"]
        if maximum <= 0 or not math.isfinite(maximum):
            raise ValueError
        if a.get("damage_break_at") is not None:
            return _sim.damage_to_break(a["hp"], maximum, a["damage_break_at"])
        pct = a["damage_break_pct"]
        taken = a.get("break_dmg", 0)
        if not 0 < pct <= 1 or not math.isfinite(taken) or taken < 0:
            raise ValueError
        return max(1.0, pct * maximum - taken)
    except (KeyError, TypeError, ValueError, OverflowError) as error:
        raise ValueError("状态资料不完整，无法读取破气线") from error


def _skill_base(s: str) -> str:
    import re

    return re.sub(r"(_p\d)?(_u)?$", "", s or "")


def _lost_skills(h: dict, rank_after) -> int:
    """Damaging skills of hero `h` (state_json actor) usable from its rank now but not from
    `rank_after`."""
    if not rank_after or rank_after == h["rank"]:
        return 0
    from . import load_db
    from .combat_policy import knowledge

    k = knowledge(load_db())
    lost = 0
    for sid in h.get("skills") or []:
        c = k.skill(sid)
        if c is None or c.friendly or not c.launch or max(c.dmg or (0, 0)) <= 0:
            continue
        lost += h["rank"] in c.launch and rank_after not in c.launch
    return lost


def lungs_rank(battle, n: int = 4, seed: int = 7, acts=None, *, db=None) -> list[tuple]:
    """Rank skills by score, with a tactical tag and a reason. Items are evaluated separately."""
    st0 = json.loads(battle.state_json())
    actors = st0["actors"]
    cur = battle.current
    if cur is None:
        return []
    me = actors[cur]
    acts = [tuple(a) for a in (acts if acts is not None else battle.legal_actions()) if a[0] < 128 or a[0] == 255]
    need = {a["index"]: breath_need(a) for a in actors}
    infl = {i for i, v in need.items() if v > 0}
    dry_lungs = {a["index"] for a in actors if a["id"] in LUNG_IDS} - infl
    both = len(infl) >= 2
    bounds = exhale_bounds(db, len(infl))
    core = next((a["index"] for a in actors if a["id"] == LUNGS_CORE and a["alive"] and not a["corpse"]), None)
    heroes = [a for a in actors if a["team"] == "heroes" and a["alive"] and not a["corpse"]]
    low = {h["index"] for h in heroes if h["hp"] < LOW_HP * max(1, h["max_hp"]) or h.get("deaths_door")}
    stressed = {h["index"] for h in heroes if h["stress"] >= HIGH_STRESS}
    # split breakers (see SPLIT_W): both lungs hold a breath
    back = next((a for a in actors if a["id"] == LUNG_IDS[1] and a["index"] in infl), None)
    front = next((a for a in actors if a["id"] == LUNG_IDS[0] and a["index"] in infl), None)
    # the breaker is picked among the heroes still to act this round (the current one included)
    togo = {cur, *(st0.get("queue") or [])}
    spec = back_breaker(actors, back, togo) if (both and back is not None and front is not None and lungs_split_on()) else None
    spec_later = spec is not None and spec != cur and spec in (st0.get("queue") or [])
    out = []
    for act in acts:
        sk, tg = act
        if sk == 255:
            out.append((act, -100.0, "other", "pass"))
            continue
        skill = me["skills"][sk] if sk < len(me["skills"]) else "?"
        if _skill_base(skill) in LUNGS_AVOID:
            out.append((act, -60.0, "avoid", f"{skill}：可能挤走能攻击后肺的前排英雄"))
            continue
        try:
            outs = [json.loads(o) for o in battle.probe_states(int(sk), int(tg), n, seed)]
        except Exception:  # noqa: BLE001
            outs = []
        if not outs:
            out.append((act, -5.0, "other", f"{skill}：测不出效果"))
            continue
        k = len(outs)
        dmg = {i: sum(max(0, actors[i]["hp"] - o["actors"][i]["hp"]) for o in outs) / k for i in range(len(actors))}
        heal = {h["index"]: sum(max(0, o["actors"][h["index"]]["hp"] - h["hp"]) for o in outs) / k for h in heroes}
        relief = {h["index"]: sum(max(0, h["stress"] - o["actors"][h["index"]]["stress"]) for o in outs) / k for h in heroes}
        killed_lung = sum(1 for o in outs for i in (a["index"] for a in actors if a["id"] in LUNG_IDS and a["alive"] and not a["corpse"])
                          if not o["actors"][i]["alive"] or o["actors"][i]["corpse"]) / k
        brk = {i: sum(1 for o in outs if not (o["actors"][i].get("tokens") or {}).get(BREATH)) / k for i in infl}
        # heroes this action moves (solo, swaps; razor's wit and duelist's advance step forward 1):
        # the line-up is built so that the hellion at rank 1 reaches the back lung (iron swan) and
        # the doctor at 4 throws the grenade. Cost = damaging skills a moved hero can no longer use.
        moved = sum(_lost_skills(h, o["actors"][h["index"]]["rank"]) for o in outs for h in heroes) / k
        p_break = max(brk.values()) if brk else 0.0
        core_dmg = dmg.get(core, 0.0) if core is not None else 0.0
        blight = 0.0
        if core is not None:
            k0 = {d[0] for d in actors[core]["dots"]}
            blight = sum(1 for o in outs for d in o["actors"][core]["dots"] if d[0] not in k0) / k
        lung_dry = sum(dmg[i] for i in dry_lungs)
        lung_wet = sum(dmg[i] for i in infl)
        overflow = sum(max(0.0, dmg[i] - need[i]) for i in infl)
        best_heal = sum(heal[i] / max(1, actors[i]["max_hp"]) for i in low)
        best_relief = sum(relief[i] for i in stressed)
        tag, sc, why = "other", 0.0, skill
        if p_break > 0 or lung_wet > 0:
            # damage on a breath: the break chance first, then the progress toward it (adds up)
            prog = min(1.0, lung_wet / max(1.0, min(need[i] for i in infl)))
            sc = 70.0 + 30.0 * p_break + 20.0 * prog - 0.3 * overflow + 0.5 * core_dmg + 2.0 * max(0, len([i for i in infl if brk[i] > 0]) - 1)
            if p_break >= 0.5:
                tag, why = "break", f"{skill}：破气（成功率约 {p_break:.0%}，溢出约 {overflow:.0f}，顺带打核心 {core_dmg:.0f}）"
            else:
                tag, why = "chip", f"{skill}：打充气的肺攒破气伤害（约 {lung_wet:.0f}，这一下破气约 {p_break:.0%}）"
        elif core_dmg > 0 or blight > 0:
            tag = "core"
            sc = 30.0 + core_dmg + 4.0 * blight
            why = f"{skill}：打核心（约 {core_dmg:.0f}{'，挂腐蚀' if blight > 0 else ''}）"
        # Rule 6. With no breath standing: heal / relieve before damage. With a breath: breaking
        # it is the protection (the exhale hits all four), so only a hero about to die (death's
        # door, or hp the exhale can take) is healed first; relief waits for the breath.
        if best_heal > 0:
            mortal = [i for i in low if actors[i].get("deaths_door")
                      or bounds is not None and actors[i]["hp"] <= bounds[1]]
            if not infl:
                hs = 110.0 + 50.0 * best_heal
            elif mortal and any(heal[i] > 0 for i in mortal) and (tag != "break" or p_break < SURE_BREAK):
                hs = 95.0 + 50.0 * best_heal
            else:
                hs = 20.0 + 50.0 * best_heal
            if hs > sc:
                tag, sc, why = "heal", hs, f"{skill}：先治疗血量低于 40% 的英雄"
        if best_relief > 0 and tag != "heal":
            rs = (105.0 if not infl else 25.0) + 5.0 * best_relief
            if rs > sc:
                tag, sc, why = "relief", rs, f"{skill}：先给压力 ≥{HIGH_STRESS} 的英雄减压"
        if spec is not None and tag in ("break", "chip"):
            on_back, on_front = dmg[back["index"]] > 0, dmg[front["index"]] > 0
            if spec == cur and on_front and not on_back:
                sc -= SPLIT_W
                why += "；两肺都充气，我专打后肺"
            elif spec == cur and on_back:
                sc += SPLIT_W / 2
                why += "；两肺都充气，我专打后肺"
            elif spec_later and on_back and not on_front:
                sc -= SPLIT_W
                why += f"；后肺留给{actors[spec]['id']}，这回合合力破前肺"
        if (tg in dry_lungs or lung_dry > 0) and not lung_wet and not core_dmg and not blight:
            sc = min(sc, -101.0)
            why += "；只打到没充气的肺"
        if killed_lung > 0:
            sc -= 60.0 * killed_lung
            why += "；会打死肺（之后核心的两招变成打 2 人）"
        if moved > 0 and tag not in ("heal",):
            sc -= 15.0 * moved
            why += f"；换位后少 {moved:.1f} 个能用的攻击技能"
        if tag == "other" and skill.endswith("_move"):
            sc -= 10.0
        out.append((act, round(sc, 2), tag, why))
    out.sort(key=lambda x: -x[1])
    return out


class LungsScript:
    """Simulator policy: the script's top action (falls back to `heur` with nothing to rank)."""

    def __init__(self, heur, n: int = 6, seed: int = 7):
        self.heur, self.n, self.seed = heur, n, seed
        self.k = 0

    def act(self, b):
        self.k += 1
        r = lungs_rank(b, self.n, (self.seed * 7919 + self.k) & 0xFFFFFFFF)
        return r[0][0] if r and r[0][1] > -100 else self.heur.act(b)


# Break ties within the top tactical tier by comparing likely party states after a short horizon.
DEAD_WIN = 0.02        # every candidate's rollout P(win) at or below this = rollouts give no signal
POS_ROUNDS = 2
POS_N = 24
POS_TIER = 15.0        # script score band of the scored tier
POS_K = 4
POS_W = {"core": 4.0, "hp": 1.0, "death": 1.5, "exhale": 0.4, "stress": 0.05}


def rollouts_dead(table) -> bool:
    """Return whether every measured candidate is at or below the low clear-rate threshold."""
    rows = [r[1] for r in table or [] if isinstance(r[1], dict)]
    return bool(rows) and all((st.get("win") or 0.0) <= DEAD_WIN for st in rows)


def position_score(st0: dict, st1: dict, exhales: int) -> float:
    def by(st, cls):
        return next((a for a in st["actors"] if a["id"] == cls), None)

    c0, c1 = by(st0, LUNGS_CORE), by(st1, LUNGS_CORE)
    core = 0.0
    if c0 is not None and c1 is not None:
        core = (c0["hp"] - (c1["hp"] if c1["alive"] and not c1["corpse"] else 0)) / max(1, c0["max_hp"])
    h0 = [a for a in st0["actors"] if a["team"] == "heroes" and a["alive"] and not a["corpse"]]
    h1 = {a["index"]: a for a in st1["actors"]}
    alive = [h1[a["index"]] for a in h0 if h1[a["index"]]["alive"] and not h1[a["index"]]["corpse"]]
    deaths = len(h0) - len(alive)
    hp = sum(a["hp"] / max(1, a["max_hp"]) for a in alive) / max(1, len(h0))
    stress = sum(max(0, h1[a["index"]]["stress"] - a["stress"]) for a in h0 if h1[a["index"]]["alive"])
    w = POS_W
    return w["core"] * core + w["hp"] * hp - w["death"] * deaths - w["exhale"] * exhales - w["stress"] * stress


def position_scores(battle, acts, weights, seed: int = 0, n: int = POS_N, rounds: int = POS_ROUNDS) -> dict:
    """Mean position score `rounds` rounds after each act (heuristic play after it, common random
    numbers across acts). {act: score}"""
    from .action_agent import HeuristicAgent

    st0 = json.loads(battle.state_json())
    r0 = battle.round
    out = {}
    for act in acts:
        tot = 0.0
        for j in range(n):
            b = battle.copy()
            b.reseed((seed * 1000003 + j) & 0xFFFFFFFF)
            b.enable_log()
            l0 = len(b.log())
            b.step(*act)
            ag = HeuristicAgent(weights, 1, seed + j)
            while b.outcome == "ongoing" and b.current is not None and b.round < r0 + rounds:
                b.step(*ag.act(b))
            ex = sum(1 for x in b.log()[l0:] if x.startswith(f"{LUNGS_CORE} uses lungs_core_exhale"))
            tot += position_score(st0, json.loads(b.state_json()), ex)
        out[tuple(act)] = tot / n
    return out


def lungs_pick(battle, weights, seed: int = 0, use_position: bool = True, *,
               explore: bool = False, db=None) -> tuple | None:
    """(act, reason, ranked) for low-signal lungs turns: the script's top tier,
    ordered by the position score (or the script alone). ranked = [(act, script score, tag,
    reason, position score or None)]."""
    r = lungs_rank(battle, 6, seed, db=db)
    if not r:
        return None
    top = r[0][1]
    # the position score orders options of the top one's kind only (a break stays a break: the
    # heuristic play-out after a non-breaking option often "breaks it later", which the live party
    # cannot count on)
    tier = [x for x in r if x[1] >= top - POS_TIER and x[1] > -50 and (x[2] == r[0][2] or r[0][2] not in ("break", "heal"))][:POS_K]
    pos = {}
    if use_position and len(tier) > 1:
        try:
            pos = position_scores(battle, [x[0] for x in tier], weights, seed)
        except Exception:  # noqa: BLE001 - fall back to the rule order
            pos = {}
    ranked = [(x[0], x[1], x[2], x[3], pos.get(tuple(x[0]))) for x in r]
    if pos:
        best = max(tier, key=lambda x: (round(pos[tuple(x[0])], 3), x[1]))
        how = f"推演胜率过低或接近，按 {POS_ROUNDS} 回合后的局面分在规则前 {len(tier)} 名里选（{pos[tuple(best[0])]:+.2f}）"
    else:
        best = r[0]
        how = "推演胜率过低或接近，按肺的规则排序"
    if explore:
        import random

        # Use a stable seed to sample only moves in the same tactical tier.
        comparable = [x for x in tier if x[2] == best[2] and
                      (pos[tuple(x[0])] >= pos[tuple(best[0])] - 0.05 if pos else x[1] >= best[1] - 5)]
        if len(comparable) > 1:
            rng = random.Random((seed << 32) ^ (battle.round << 16) ^ battle.current)
            best = rng.choice(comparable)
            how = f"推演胜率过低或接近，随机种子 {seed} 在 {len(comparable)} 个同类近分动作中选取"
    return best[0], f"{how}：{best[3]}", ranked
