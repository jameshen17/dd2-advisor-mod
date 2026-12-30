"""Select a combat action from the observed board and legal moves."""
from __future__ import annotations

import json
import os

from . import Battle, GameDb
from .search import ITEM_ROLLOUTS

PASS = 255
ITEM_BASE = 128


def rel_curses_enabled() -> bool:
    """Include assigned relationship modifiers when enabled."""
    return os.environ.get("DD2_REL_CURSE", "1") != "0"


def rel_curses(actor: dict, hero_slots: dict | None = None) -> list:
    """Keep the assigned definition. Its weight is used at assignment, not on each cast."""
    out = []
    for sk in actor.get("m_CombatSkills") or []:
        modifier = sk.get("m_SkillModifier") or {}
        if modifier.get("m_SourceType") != "relationship" or not (
                sk.get("m_IsEquipped") or sk.get("m_IsAlwaysEquipped")):
            continue
        guid = modifier.get("m_SourceActorGuid")
        slot = (hero_slots or {}).get(guid, -1) if guid else None
        out.append([sk["m_SkillId"], modifier.get("m_SkillModifierDefinition"), slot])
    return out

def saved_damage_break_line(actor: dict, token_id: str, *, db=None, public_only=False) -> float | None:
    """Read an absolute HP threshold from a matching removable token."""
    if db is None:
        from . import load_db
        db = load_db()
    condition_id = {"lung_inflate": "lung_deflation_damage",
                    "torso_windup": "torso_windup_damage_threshold"}[token_id]
    offset = json.loads(db.token_info(token_id) or "{}").get("remove_damage_pct")
    if not isinstance(offset, (float, int)) or not 0 < offset <= 1:
        if token_id == "lung_inflate":
            raise ValueError("状态资料不完整，无法读取破气线")
        return None
    for token in actor.get("TokenContainer") or []:
        if token.get("m_Definition") != token_id or (public_only and token.get("m_IsHidden")):
            continue
        for condition in token.get("m_RemoveAnyConditions") or []:
            ratio = condition.get("m_VariableConditionNumber")
            if (condition.get("m_ConditionDefinition") == condition_id
                    and type(ratio) in (int, float) and -offset - .001 <= ratio <= 1 - offset + .001):
                return float(ratio)
    return None


def battle_style() -> str:
    """Battle style: DD2_STYLE (conservative / balanced / aggressive), default conservative
    (prioritizes recovery for later battles)."""
    import os

    from .tactics import DEFAULT_STYLE, STYLES

    s = os.environ.get("DD2_STYLE", DEFAULT_STYLE)
    return s if s in STYLES else DEFAULT_STYLE


_KNOWLEDGE: dict = {}


def knowledge(db):
    from .tactics import Knowledge

    k = _KNOWLEDGE.get(id(db))
    if k is None:
        k = _KNOWLEDGE[id(db)] = Knowledge(db)
    return k

def tactical_pick(battle, scored, weights, seed, db, style, plan, memory, boss, search, budget=None,
                  reinforcement=False, lungs_explore=False, pre_boss=False, ledger=None, continuation=None):
    """Rank legal skills using the current battle and the active boss strategy."""
    from .bossplan import chapter_candidates, choose_failure_hero, is_lungs, lungs_pick, rollouts_dead

    if battle is not None and scored and (selection := choose_failure_hero(
            battle, weights, seed, allowed_actions={action for action, _ in scored})) is not None:
        action, stats = selection
        return action, stats, [], {"mode": "failure_target", "style": "clear",
                                   "safe": 0, "candidates": len(scored), "rules": [], "table": []}
    if battle is not None and boss is not None and boss.key.startswith("boss_eyes"):
        from . import eyes

        if (decision := eyes.pick(battle, scored)) is not None:
            return decision
    scored = chapter_candidates(db, battle, boss, scored)

    lungs = is_lungs(boss)
    final_boss = boss is not None and boss.key.startswith(("boss_brain_lock_", "boss_eyes", "boss_arms_", "boss_body_", "boss_god"))
    clear_first = final_boss or (lungs and os.environ.get("DD2_LUNGS_CLEAR_FIRST", "1") != "0")
    script_on = os.environ.get("DD2_LUNGS_SCRIPT", "1") != "0"
    if lungs and script_on and battle is not None:
        from . import lungs as policy

        lungs_status = {}
        if policy.enabled() and (rows := policy.rank(
                battle, seed, knowledge=knowledge(db),
                opening=(memory or {}).get("lungs_opening"), status=lungs_status)):
            legal = {action for action, _ in scored}
            rows = [row for row in rows if row[0] in legal]
        else:
            rows = []
        if rows:
            act, _, rule, why = rows[0]
            return act, {}, [], {"mode": "lungs", "style": "clear", "safe": 0,
                                  "candidates": len(rows), "lungs_v2": True,
                                  "rules": [(rule, 0.0, why)], "table": [],
                                  "lungs_ranking": rows, **lungs_status}
    if search == "v8":
        from .search import choose_v8

        result = choose_v8(battle, scored, weights, seed, knowledge(db), style, plan, memory,
                           boss=boss, budget=budget, reinforcement=reinforcement, clear_first=clear_first,
                           pre_boss=pre_boss, ledger=ledger, continuation=continuation)
    else:
        from .tactics import choose

        result = choose(battle, scored, weights, seed, knowledge(db), style, plan, memory, boss=boss,
                        reinforcement=reinforcement, clear_first=clear_first, pre_boss=pre_boss)
    if result is None or not lungs:
        return result

    act, stats, hits, info = result
    table = info.get("table")
    use_script = rollouts_dead(table)
    if clear_first and table:
        # Use the same tolerance when all win estimates are close.
        from .tactics import CLEAR_WIN_TIE

        wins = [st["win"] for _, st, _, _ in table]
        use_script |= len(wins) > 1 and max(wins) - min(wins) <= CLEAR_WIN_TIE + 1e-9
    if use_script and script_on:
        pick = lungs_pick(battle, weights, seed, os.environ.get("DD2_LUNGS_POSITION", "1") != "0",
                          explore=clear_first and lungs_explore, db=db)
        if pick is not None and (battle is None or tuple(pick[0]) in dict(scored)):
            act = tuple(pick[0])
            if clear_first:
                stats = next((st for a, st, _, _ in table if a == act), {})
            info = {**info, "lungs_script": True, "rules": [("lungs_script", 0.0, pick[1]), *info["rules"]]}
            if clear_first and "win" in stats:
                info["value"] = stats["win"]
    return act, stats, hits, info


def attrition_choice(rows, ledger, sample):
    """Refine only near-ties with meaningful differences in per-hero attrition."""
    from .rollout_comparisons import remember
    from .search import InvalidRollout, merge

    def order(entry):
        _, heuristic, r = entry
        return r["win"], r["clean"], -r["deaths"], heuristic

    def risk(entry):
        # Rust sums each hero's shortfall separately; excess HP on a tank
        # cannot cancel a low-HP ally. Meltdown is a probability, not a count.
        r = entry[2]
        return sum(r.get(k, 0.) for k in ("low_hp", "stress_hi", "meltdown"))

    def finalists(group, tolerance):
        for metric in ("win", "clean", "deaths"):
            sign = -1 if metric == "deaths" else 1
            top = max(sign*r[metric] for _, _, r in group)
            group = [row for row in group if sign*row[2][metric] >= top-tolerance-1e-9]
        return group

    leader = max(rows, key=order)
    original = leader[0], leader[2], {}
    n = leader[2].get("n", 0)
    if n < 2 or any(s.get("n") != n or s.get("timeouts") or s.get("invalid") for _, _, s in rows):
        return original
    close = finalists(rows, 1/n)
    # Keep the original lexicographic winner as a control even if another
    # candidate has a much better clean rate with one fewer win.
    rival = min(close, key=lambda x: (risk(x), -x[1]))
    gap = risk(leader)-risk(rival)
    if gap <= 1e-9 or (n < 64 and gap < .10):
        return original
    pair = [leader, rival]
    added = max(0, 64-n)
    if added * len(pair) > ledger.remaining:
        return original
    ledger.admit(len(pair), added)
    actions = [row[0] for row in pair]
    audit = dict(initial=leader[0], candidates=actions, added=added, initial_n=n)
    if added:
        extra = sample(actions, added)
        if len(extra) != len(pair) or any(r.get("invalid") or r.get("requested") != added for r in extra):
            raise InvalidRollout("invalid paired attrition batch")
        if any(r.get("timeouts") or r["n"] != added for r in extra):
            return leader[0], leader[2], dict(audit, discarded="censored")
        pair = [(a, h, merge(r, e)) for (a, h, r), e in zip(pair, extra, strict=True)]
        remember(actions, [r for _, _, r in pair])
    options = finalists(pair, 1/(n+added))
    best = min(options, key=lambda row: (risk(row), -row[1]))
    return best[0], best[2], dict(audit, risks=list(map(risk, pair)),
                                  refined=[dict(action=a, rollouts=r) for a, _, r in pair])


def attrition_ranking_enabled(config, mode, chapter):
    # Limit attrition ranking to the supported chapters and encounter types.
    if (not config or config.startswith("mountain") or "_dungeon_" in config or mode
            or os.environ.get("DD2_ATTRITION_RANK", "1") == "0"):
        return False
    other_chapters = os.environ.get("DD2_ATTRITION_OTHER_CHAPTERS") == "1"
    if config.startswith("cultist_guardian_"):
        if chapter == "eyes" and config.startswith("cultist_guardian_biome_1_altar_"):
            return True
        return (chapter == "eyes" or other_chapters) and os.environ.get("DD2_ATTRITION_GUARDIANS") == "1"
    return chapter in ("eyes", "body") or other_chapters


def rescue_sample_budget(state, config, mode, requested):
    """Opt-in paired search extension for critical ordinary/guardian turns."""
    if (os.environ.get("DD2_RESCUE_SAMPLES", "0") != "1" or requested != 16
            or not config or mode or "_dungeon_" in config or config.startswith("mountain_")):
        return requested
    critical = any(unit["alive"] and not unit["corpse"] and unit["team"] == "heroes"
                   and (unit["deaths_door"] or unit["hp"] <= 0.3 * unit["max_hp"])
                   for unit in state["actors"])
    return 48 if critical else requested


def _triage(legal, actors):
    """Return a medicine choice and reserved actions, or defer to general scoring."""
    items = {a: label.partition(" -> ")[0] for a, label in legal.items() if ITEM_BASE <= a[0] < PASS}
    if (not items or not any(slot < ITEM_BASE for slot, _ in legal)
            or any(a[0] == PASS and label != "pass" for a, label in legal.items())
            or any(name not in {"item:healing_consumable_1", "item:spring_water", "item:laudanum"}
                   for name in items.values())):
        return None
    scores = {}
    for action, name in items.items():
        target = actors[action[1]]
        if target["team"] != "heroes" or not target["alive"] or target["corpse"] or target["max_hp"] <= 0:
            return None
        hp, stress = target["hp"] / target["max_hp"], target["stress"]
        if name == "item:healing_consumable_1" and hp <= .40:
            scores[action] = (4 if hp <= 0 else 3, -hp, stress)
        if name == "item:spring_water" and (hp <= .30 or stress >= 7):
            scores[action] = (4 if hp <= 0 else 2, stress / 10 - hp, -hp)
        if name == "item:laudanum":
            horror = any(dot.startswith("horror") and turns for dot, turns in target["dots"])
            if stress >= 6 or horror:
                scores[action] = (1, stress + 3 * horror, -hp)
    return max(scores, key=scores.get, default=None), items


def choose_prepared(battle, db, weights, *, allowed=None, memory=None, config="", torch=100.0,
                    profile="trained", seed=42, baseline_weights=None, simplified_samples=16,
                    budget=None, ledger=None, shared_context=None, chapter="", rollout_threads=None, preview=None):
    """Choose from the executable actions on a hero-turn board without advancing its RNG."""
    from .eyes import held_item_reason
    from .bossplan import configure, live_enemy_ids, tactic_record
    from .lair_policy import mode_for
    from .search import (BOUNDED, CONTINUATION, CONTINUATION_CAP, ORIGINAL, InvalidRollout, WorkBudget,
                         censored_candidates, empty_rollouts, merge, timeout_fallback)

    if profile not in ("simplified", "trained_original_budget", "trained_fast", "trained", "continuation", "combo"):
        raise ValueError(f"unknown combat profile: {profile}")
    # Search horizon belongs to a copy. Never shorten the settlement battle.
    if config or battle.round_limit > 30:
        battle = battle.copy()
        battle.configure_round_limit(config, True)
    state = json.loads(battle.state_json())
    legal = {tuple(a): label for a, label in zip(battle.legal_actions(), battle.action_labels(), strict=True)}
    if allowed is not None:
        legal = {a: label for a, label in legal.items() if a in allowed}
    offered = legal
    enemies = live_enemy_ids(state)
    legal = {a: label for a, label in legal.items() if not held_item_reason(chapter, config, enemies, label)} or legal
    if not legal:
        raise InvalidRollout("no executable action at hero decision")
    if shared_context is None:
        reinforcement = os.environ.get("DD2_REINFORCEMENT_FINISH", "1") != "0" and bool(config and db.battle_waves(config))
        shared_context = (battle_style(), reinforcement, "_dungeon_2" in config)
    style, reinforcement, pre_boss = shared_context
    boss = configure(battle, db, state=state)
    requested_profile = profile
    mode = mode_for(config, enemies)
    if profile == "combo":
        profile = "trained" if mode or config.startswith("mountain_boss_") else "simplified"
    guardian_items = profile == "simplified" and config.startswith("cultist_guardian_")
    if profile == "continuation":
        budget = budget or CONTINUATION
    elif profile == "trained_original_budget":
        budget = budget or ORIGINAL
    else:
        budget = budget or BOUNDED
    if ledger is None:
        ledger = WorkBudget(6000 if profile == "trained_original_budget" else 720)
    started = ledger.used
    item_playouts = 0
    continuation_tactics = {}
    item_scores = {}
    tactical_scores = {}
    medicines = {}
    rollout_options = {} if rollout_threads is None else {"threads": rollout_threads}

    def result(action, stats, info):
        selected = info["mode"] if info["mode"] in {"lair", "lair_approach", "eyes"} else profile
        if selected == "trained" and config.startswith("mountain_boss_"):
            selected = "chapter"
        ranked = {row["action"]: row for row in info.get("candidate_scores", ())}
        ranked.update({move: {"heuristic": value, "rollouts": None}
                       for move, value, _, _ in info.get("eyes_ranking", info.get("finals_ranking", ()))})
        audit = []
        for move, label in offered.items():
            row = ranked.get(move, {})
            heuristic = row.get("heuristic", tactical_scores.get(move))
            rolls = row.get("rollouts") or item_scores.get(move)
            reason = None
            if heuristic is None and not (rolls and rolls.get("n")):
                reason = (held_item_reason(chapter, config, enemies, label) if move not in legal else None)
                if move in medicines:
                    reason = "暂留药品，等待低血或高压目标"
                if not reason:
                    if info["mode"] in {"forced", "only_legal", "only_legal_items", "forced_frontmost_hunger"}:
                        reason = "原生强制动作或唯一可执行动作，无需比较"
                    elif selected in {"lair", "lair_approach"}:
                        reason = "巢穴规则保留此道具，或只剩一个可执行动作"
                    elif profile == "simplified" and not guardian_items and ITEM_BASE <= move[0] < PASS:
                        reason = "此配置的简化策略没有启用战斗道具比较"
                    elif move in item_scores:
                        reason = "道具推演没有产生有效样本"
                    elif info["mode"] == "item":
                        reason = "现行道具比较已选出动作，未进入后续技能推演"
                    elif ITEM_BASE <= move[0] < PASS and not budget.items:
                        reason = "当前推演档位没有为道具分配样本"
                    else:
                        reason = "现行单步评分未返回该合法动作的分数"
            audit.append({"action": move, "label": label, "heuristic": heuristic, "rollouts": rolls,
                          "unscored_reason": reason})
        info = {**info, "candidate_scores": audit}
        return action, stats, {**info, "profile": requested_profile, "policy_path": selected,
                               "item_playouts": item_playouts,
                               "boss_tactic": tactic_record(boss),
                               "continuation_boss_tactics": list(continuation_tactics.values()),
                               "playouts_used": ledger.used - started, "playout_cap": ledger.cap}

    from . import cowardice
    if cowardice.applies(config, chapter):
        cowardice_rows = cowardice.rank(battle, db, state, legal, seed)
        if cowardice_rows:
            action, _, rule, reason = cowardice_rows[0]
            return result(action, {}, {"mode": "finals", "rules": [(rule, 0.0, reason)],
                                       "finals_ranking": cowardice_rows})

    def candidate_log(actions, scores, rows):
        scores = dict(scores)
        rows = dict(rows)
        return [{"action": action, "label": label, "heuristic": scores.get(action),
                 "rollouts": rows.get(action)}
                for action, label in actions.items()]

    def compare_censored(board, rows, scores, weights, info, *, reuse_seed=False):
        rows = dict(rows)
        contenders = censored_candidates(rows)
        if not contenders:
            return None
        initial_timeouts = sum(row.get("timeouts", 0) for row in rows.values())
        extended = None
        if config and all(row.get("requested", 0) == row.get("timeouts") and row.get("timeouts")
                          for row in rows.values()):
            trial = board.copy()
            if trial.configure_round_limit(config, False) is None and trial.round_limit > board.round_limit:
                extended = trial
        retry_n = next(iter(rows.values())).get("requested", 0)
        replaying = extended is not None and reuse_seed and ledger.remaining >= len(contenders) * retry_n
        added = ledger.admit(len(contenders), retry_n if replaying else 4)
        if added:
            fresh = rollout_stats(extended if extended is not None else board, contenders, weights,
                                  seed if replaying else seed ^ 0x62B00C19, added, **rollout_options)
            for action, row in zip(contenders, fresh, strict=True):
                if row.get("invalid"):
                    raise InvalidRollout(f"invalid censoring resample for {action}: {row['invalid']}")
                rows[action] = row if replaying else merge(rows[action], row)
        scored = dict(scores)

        def order(action):
            row = rows[action]
            deaths = row.get("deaths", 0) if usable_rollouts(row) else float("inf")
            return row["win"], row["clean"], -deaths, scored.get(action, 0)

        action = max(rows, key=order)
        row = rows[action]
        unresolved = bool(censored_candidates(rows))
        mode = ("timeout_heuristic" if not any(usable_rollouts(st) for st in rows.values())
                else "censored_lower_bound" if unresolved else "censoring_resolved")
        reason = {"timeout_heuristic": "全部样本未决，按合法单步分数选招",
                  "censored_lower_bound": "截断未决，按胜率下界选招",
                  "censoring_resolved": "复测后的胜率界限可区分首选"}[mode]
        diagnostics = [{"action": move, "requested": stats.get("requested", 0),
                        "timeouts": stats.get("timeouts", 0), "win_bounds": stats.get("censored_win_bounds")}
                       for move, stats in rows.items()]
        info = {**info, "mode": mode, "candidate_scores": candidate_log(legal, scores, rows.items()),
                "timeouts": sum(r["timeouts"] for r in diagnostics),
                "extended": bool(added and extended is not None),
                "censoring": {"unresolved": unresolved, "added_per_candidate": added,
                              "initial_timeouts": initial_timeouts, "candidates": diagnostics, "reason": reason}}
        return result(action, row if usable_rollouts(row) else {}, info)

    if profile != "simplified":
        from .lair_policy import pick
        if mode in {"lair", "lair_approach"}:
            if (requested_profile == "combo" and "_dungeon_" in config and not config.startswith("mountain")
                    and os.getenv("DD2_LAIR_TRIAGE", "1") != "0"):
                choice = _triage(legal, state["actors"])
                if choice is not None:
                    action, candidates = choice
                    if action is not None:
                        tactical_scores[action] = 1.
                        return result(action, {}, {"mode": "item", "item_reason": "优先救治低血或高压队友",
                                                   "item_gains": {}})
                    medicines = candidates
                    legal = {a: label for a, label in legal.items() if a not in medicines}
                    battle = battle.copy_without_items()
            region = config.partition("_")[0] if chapter == "eyes" else ""
            action = pick(battle, legal, state=state,
                          reserve=mode == "lair_approach" and config.startswith("farm_"),
                          region=region, scored=tactical_scores)
            return result(action, {}, {"mode": mode, "lair_rules": f"eyes_{region}" if region else "standard"})
        if mode == "eyes":
            from . import eyes

            decision = eyes.pick(battle, list(legal.items()))
            if decision is None:
                raise InvalidRollout("Focused Fault probe produced no action")
            action, stats, _, info = decision
            return result(action, stats, info)

    from .rollout_mode import screening_policy
    screen = screening_policy.get()
    racing = screen is not None and (guardian_items or config.startswith("mountain_boss_brain"))

    def item_rollouts(board, acts, w, salt, n):
        nonlocal item_playouts
        reserve = ledger.cap // 2
        if racing and len(acts) > 2 and n == 8 and ledger.remaining >= reserve + n * len(acts):
            rows = screen.race(board, acts, w, salt, n, rollout_threads,
                                     baseline=next(iter(item_scores.values())))
            cost = sum(r["requested"] for r in rows)
            ledger.take(cost)
        else:
            n = ledger.admit(len(acts), n, reserve=reserve)
            cost = n * len(acts)
            rows = rollout_stats(board, acts, w, salt, n, **rollout_options) if n else [empty_rollouts() for _ in acts]
        item_playouts += cost
        invalid = [(a, stats["invalid"]) for a, stats in zip(acts, rows, strict=True) if stats.get("invalid")]
        if invalid:
            raise InvalidRollout(f"invalid simulator item rollouts: {invalid}")
        item_scores.update(zip(acts, rows, strict=True))
        return rows

    skills = [(a, label) for a, label in legal.items() if a[0] < ITEM_BASE or a[0] == PASS]
    forced = [(a, label) for a, label in skills if a[0] == PASS and label != "pass"]
    if len(forced) == 1:
        return result(forced[0][0], {}, {"mode": "forced"})
    if profile != "simplified" and forced and all(label.startswith("harvest_hunger -> ") for _, label in forced):
        a, _ = min(forced, key=lambda row: state["actors"][row[0][1]]["rank"] or 0)
        return result(a, {}, {"mode": "forced_frontmost_hunger"})
    items = {a for a in legal if ITEM_BASE <= a[0] < PASS}
    from . import lock_victory
    if lock_victory.applies(config, enemies, chapter) and len(legal) > 1:
        if profile == "continuation" and len(legal) > CONTINUATION_CAP:
            scores = [(a, value) for a, value in battle.heuristic_scores(weights, budget.heuristic, seed)
                      if a in legal]
            if not scores:
                raise InvalidRollout("no executable heuristic continuation for terminal Denial")
            action = max(scores, key=lambda row: row[1])[0]
            return result(action, {}, {"mode": "budget_heuristic",
                                       "candidate_scores": candidate_log(legal, scores, ())})

        def draw(moves, n, extra):
            nonlocal item_playouts
            item_playouts += n * sum(a in items for a in moves)
            salt = seed ^ 0x62B00C19 if extra else seed
            return rollout_stats(battle, moves, weights, salt, n, **rollout_options)

        def validate(moves, n):
            nonlocal item_playouts
            item_playouts += n * sum(a in items for a in moves)
            for a in moves:
                raw, _ = forecast_continuation(
                    battle, a, db, weights, (seed ^ 0x6A09E667) & 0xFFFFFFFF, n, key_enemy(state),
                    ledger, memory, config=config, torch=torch, shared_context=shared_context,
                    boss_log=continuation_tactics, chapter=chapter)
                yield rollout_summary(raw)

        ranking = lock_victory.shortlist(battle, state, legal, items, seed) if profile == "trained" else []
        action, rows, validation = lock_victory.choose(
            list(legal), items, budget, ledger, draw, validate if profile == "trained" else None,
            preview=preview, ranking=ranking)
        strategy = "paired_continuation" if validation else "heuristic"
        audit = {a: {**r, **({"paired_continuation": validation[a]} if a in validation else {})}
                 for a, r in rows.items()}
        info = {"mode": "lock_victory", "candidate_scores": candidate_log(legal, ranking, audit),
                "budget": {"level": "lock_victory",
                           "validation": "focus_pair" if ranking else strategy}}
        if action in items:
            best_skill = max((r["win"] for a, r in rows.items() if a not in items), default=None)
            info.update(mode="item", item_reason="四锁终战按同种子取胜次数选择道具",
                        item_gains={"win": rows[action]["win"], "best_skill_win": best_skill,
                                    "paired_continuation_win": validation.get(action, {}).get("win")})
        return result(action, rows[action], info)
    from . import finals
    if finals.applies(config, chapter):
        rows = finals.rank(battle, seed, allowed=legal, ambition=config == finals.AMBITION_CONFIG)
        # Keep the normal fallback when the boss or the probe binding is unavailable.
        if rows:
            action, _, rule, reason = rows[0]
            return result(action, {}, {"mode": "finals", "rules": [(rule, 0.0, reason)],
                                       "finals_ranking": rows})
    if items and (profile != "simplified" or guardian_items) and budget.items:
        item_weights = (baseline_weights or GameDb.default_weights()) if guardian_items else weights
        advice = battle_item_choice(battle, item_weights, seed, torch, n=budget.items,
                                    allowed=items | {a for a, _ in skills}, rollout=item_rollouts)
        if advice:
            _, _, action, gains, reason, stats = advice
            return result(action, stats, {"mode": "item", "item_reason": reason, "item_gains": gains})
    if len(skills) == 1:
        return result(skills[0][0], {}, {"mode": "only_legal"})
    if not skills:
        return result(next(iter(legal)), {}, {"mode": "only_legal_items"})
    board = battle if profile != "simplified" and battle.has_actor_items() else battle.copy_without_items()
    skill_set = {a for a, _ in skills}
    w = (baseline_weights or GameDb.default_weights()) if profile == "simplified" else weights
    scores = [(a, value) for a, value in board.heuristic_scores(w, 4 if profile == "simplified" else budget.heuristic, seed)
              if a in skill_set]

    if profile == "simplified":
        simplified_samples = rescue_sample_budget(state, config, mode, simplified_samples)
        score_by_action = dict(scores)
        acts = [a for a, _ in skills if a[0] != PASS] or [a for a, _ in skills]
        if (racing and guardian_items and len(acts) > 2 and simplified_samples == 16
                and ledger.remaining >= len(acts) * simplified_samples):
            rows = screen.race(board, acts, w, seed, simplified_samples, rollout_threads)
            ledger.take(sum(r["requested"] for r in rows))
        else:
            n = ledger.admit(len(acts), simplified_samples)
            rows = rollout_stats(board, acts, w, seed, n, **rollout_options) if n else []
        invalid = [(a, stats["invalid"]) for a, stats in zip(acts, rows) if stats.get("invalid")]
        if invalid:
            raise InvalidRollout(f"invalid simplified simulator rollouts: {invalid}")
        policy_scores = [(a, score_by_action.get(a, 0)) for a in acts]
        explanation = {"candidate_scores": candidate_log(legal, scores, zip(acts, rows))}
        if decision := compare_censored(board, zip(acts, rows), policy_scores, w, {}, reuse_seed=True):
            return decision
        valid = [(a, score_by_action.get(a, 0), st) for a, st in zip(acts, rows)
                 if usable_rollouts(st) and not st.get("screened_out")]
        if not valid:
            fallback = timeout_fallback(policy_scores, rows)
            if fallback:
                a, stats, _, info = fallback
                return result(a, stats, {**info, **explanation})
            return result(max(policy_scores, key=lambda entry: entry[1])[0], {},
                          {"mode": "budget_heuristic", **explanation})
        if len(valid) == len(acts) and attrition_ranking_enabled(config, mode, chapter):
            def resample(actions, count):
                return rollout_stats(board, actions, w, seed ^ 0x45D9317, count, **rollout_options)

            a, stats, audit = attrition_choice(valid, ledger, resample)
            if audit:
                explanation["attrition"] = audit
                refined = {row["action"]: row["rollouts"] for row in audit.get("refined", ())}
                for row in explanation["candidate_scores"]:
                    if row["action"] in refined:
                        row["rollouts"] = refined[row["action"]]
        else:
            a, _, stats = max(valid, key=lambda row: (row[2]["win"], row[2]["clean"], -row[2]["deaths"], row[1]))
        return result(a, stats, {"mode": "simplified", **explanation})

    scores.sort(key=lambda row: -row[1])
    def rollout_continuation(root, action, w, seed, n, key):
        return forecast_continuation(root, action, db, w, seed, n, key, ledger, memory,
                                     config=config, torch=torch, shared_context=shared_context,
                                     boss_log=continuation_tactics, chapter=chapter)

    pick = tactical_pick(board, scores, w, seed, db, style, None, memory,
                         boss, "v8", budget=budget, reinforcement=reinforcement, pre_boss=pre_boss,
                         ledger=ledger, continuation=rollout_continuation if profile == "trained" else None)
    if pick is None:
        if not scores:
            raise InvalidRollout("tactical policy had no executable action with a legal score")
        return result(scores[0][0], {}, {"mode": "budget_heuristic", "candidate_scores": candidate_log(legal, scores, ())})
    if pick[0] not in skill_set:
        raise InvalidRollout(f"tactical policy returned unverified action {pick[0]}")
    a, stats, _, info = pick
    if info.get("invalid_rollouts"):
        raise InvalidRollout(f"invalid tactical simulator rollouts: {info['invalid_rollouts']}")
    if info.get("table"):
        rows = [(act, row) for act, row, _, _ in info["table"]]
        if decision := compare_censored(board, rows, scores, w, info):
            return decision
    return result(a, stats, {**info, "candidate_scores": candidate_log(
        legal, scores, [(act, row) for act, row, _, _ in info.get("table", ())])})


def forecast_continuation(root, action, db, weights, seed, n, key, ledger, memory=None,
                          *, config="", torch=100.0, shared_context=None, boss_log=None, chapter=""):
    """Re-select at one subsequent hero decision using a small shared tactical budget."""
    from copy import deepcopy
    from .search import CONTINUATION_CAP, InvalidRollout, SearchExhausted, WorkBudget

    from .bossplan import configure, live_enemy_ids, tactic_record
    from .lair_policy import approach, mode_for, pick

    mode = mode_for(config, live_enemy_ids(json.loads(root.state_json())))
    if mode in {"lair", "lair_approach", "eyes"}:
        from .eyes import rank as eyes_rank

        board = root.copy()
        tactic = configure(board, db)
        if boss_log is not None and tactic:
            record = tactic_record(tactic)
            boss_log[record["sha256"]] = record
        paths = []
        for i in range(n):
            branch = board.rollout_branch(seed, i)
            path = [action]
            branch.step(*action)
            while branch.outcome == "ongoing" and branch.current is not None and len(path) <= 400:
                if chapter == "eyes":
                    move, _, info = choose_prepared(branch, db, weights, config=config, chapter=chapter,
                                                    torch=torch, profile="combo", shared_context=shared_context)
                    if boss_log is not None and (record := info["boss_tactic"]):
                        boss_log[record["sha256"]] = record
                elif mode == "eyes":
                    ranked = eyes_rank(branch)
                    if not ranked:
                        raise InvalidRollout("Focused Fault probe produced no action")
                    move = ranked[0][0]
                else:
                    move = pick(branch, reserve=approach(config) and config.startswith("farm_"))
                path.append(move)
                branch.step(*move)
            paths.append(path if branch.outcome != "ongoing" or len(path) <= 400 else None)
        return board.rollout_prefixes(paths, list(weights), seed, key)

    prefixes = []
    for i in range(n):
        branch = root.rollout_branch(seed, i)
        prefix = [action]
        try:
            branch.step(*action)
            if branch.outcome == "ongoing":
                search_seed = ((seed * 0x9E3779B1 + i) ^ 0xD1B54A35) & 0xFFFFFFFF
                child = WorkBudget(CONTINUATION_CAP, parent=ledger)
                follow, _, info = choose_prepared(branch, db, weights, memory=deepcopy(memory), config=config,
                                                torch=torch, profile="continuation", seed=search_seed, ledger=child,
                                                shared_context=shared_context, chapter=chapter)
                prefix.append(follow)
                if boss_log is not None and (record := info["boss_tactic"]):
                    boss_log[record["sha256"]] = record
        except (ValueError, InvalidRollout):
            prefix = []
        except SearchExhausted:
            prefix = None
        prefixes.append(prefix)
    return root.rollout_prefixes(prefixes, list(weights), seed, key)

ITEM_CLEAN_GAIN = 0.03   # an item must raise P(clean win) by this much ...
ITEM_DEATH_DROP = 0.05   # ... or cut expected deaths by this much ...
ITEM_STATE_GAIN = 0.05   # ... or improve the post-battle party state by this much
TORCH_ITEM_BELOW = 60    # torch item (+15, free action) when the torch is below this ...
TORCH_SAFE_CLEAN = 0.9   # ... and the battle is safe without it

def item_gain(row, b0, qty):
    clean = round(row["clean"] - b0["clean"], 3)
    deaths = round(row["deaths"] - b0["deaths"], 3)
    state = round(party_state(row) - party_state(b0), 3)
    if (clean >= ITEM_CLEAN_GAIN / qty or deaths <= -ITEM_DEATH_DROP / qty
            or (state >= ITEM_STATE_GAIN / qty and clean >= -0.01)):
        return clean, deaths, state
    return None


def battle_item_choice(battle: Battle, weights, seed: int, torch: float = 100.0, n: int = ITEM_ROLLOUTS, *,
                       rollout=None, allowed=None):
    """Compare legal item uses against committing a skill from the same equipped stacks."""
    bag = battle.items()
    if not any(q > 0 for _, q in bag) or battle.current is None:
        return None
    from . import eyes

    # One ranking compares the free action with keeping the bag for later.
    # If a skill wins, the generic advisor must not spend the reserved item.
    if rows := eyes.rank(battle, allowed=allowed):
        (slot, target), value, rule, reason = rows[0]
        if rule != "item" or value < 0:
            return None
        item = battle.items()[slot - ITEM_BASE][0]
        return value, item, (slot, target), {"eyes": value}, reason, {}
    w = list(weights)
    rollout = rollout or rollout_stats
    scores = [(a, value) for a, value in battle.heuristic_scores(w, 4, seed)
              if (a[0] < ITEM_BASE or a[0] == PASS) and (allowed is None or a in allowed)]
    if not scores:
        return None
    best = max(scores, key=lambda x: x[1])[0]
    b0 = rollout(battle, [best], w, seed, n)[0]
    if not usable_rollouts(b0) or b0.get("timeouts") or b0.get("invalid"):
        return None
    acts = [a for a in battle.legal_actions() if ITEM_BASE <= a[0] < PASS and (allowed is None or a in allowed)]
    if not acts:
        return None
    candidates = []
    for a, row in zip(acts, rollout(battle, acts, w, seed, n), strict=True):
        if not usable_rollouts(row) or row.get("timeouts") or row.get("invalid"):
            continue
        item, qty = bag[a[0] - ITEM_BASE]
        if item == "torch_consumable":
            if torch < TORCH_ITEM_BELOW and b0["clean"] >= TORCH_SAFE_CLEAN:
                candidates.append((1.0, item, a, {"torch": 15},
                                   f"torch {torch:.0f} < {TORCH_ITEM_BELOW}, battle safe (clean {b0['clean']:.2f})", row))
            continue
        # The resource cost of using one copy decreases with the size of its equipped stack.
        if gain := item_gain(row, b0, qty):
            clean, deaths, state = gain
            reason = (f"clean {b0['clean']:.2f}->{row['clean']:.2f}, "
                      f"deaths {b0['deaths']:.2f}->{row['deaths']:.2f}, "
                      f"state {party_state(b0):.2f}->{party_state(row):.2f}")
            candidates.append((clean - deaths + 0.5 * state, item, a,
                               {"clean": clean, "deaths": deaths, "state": state}, reason, row))
    return max(candidates, key=lambda c: c[0]) if candidates else None

ROLLOUTS = 100


def key_enemy(st: dict) -> int | None:
    """Index of the enemy that decides the battle: the living one with the most max HP
    (the librarian over its book stacks, a boss over its adds)."""
    foes = [a for a in st["actors"] if a["team"] == "enemies" and a["alive"] and not a["corpse"]]
    return max(foes, key=lambda a: a["max_hp"])["index"] if foes else None


def rollout_stats(battle: Battle, acts, weights, seed: int, n: int = ROLLOUTS, *,
                  default_threads: int = 8, threads: int | None = None) -> list[dict]:
    """Rust rollouts (`Battle.rollouts`): play each act then the heuristic (1 sample) to the
    end, n times, with common random numbers across acts. Per act: win, clean (won with no
    hero dead), any_death, deaths (count per playout), deaths_door, hp, rounds, key_dmg."""
    key = key_enemy(json.loads(battle.state_json()))
    import os

    if threads is None:
        threads = int(os.environ.get("DD2_ROLLOUT_THREADS", str(default_threads)))
    acts = [tuple(a) for a in acts]
    from .rollout_mode import rollout_arguments

    rows = battle.rollouts(acts, list(weights), n, seed & 0xFFFFFFFF, key, **rollout_arguments(threads))
    if len(rows) != len(acts) or any(row["requested"] != n or row["n"] + row["timeouts"] + row["invalid"] != n
                                    for row in rows):
        raise ValueError("simulator returned inconsistent rollout counts")
    summary = [rollout_summary(row) for row in rows]
    from .rollout_comparisons import remember
    remember(acts, summary)
    return summary


def usable_rollouts(row: dict) -> bool:
    return row.get("n", 1) > 0


def rollout_summary(row: dict) -> dict:
    result = dict(row)
    for key in ("n", "requested", "invalid", "timeouts"):
        if key in result:
            result[key] = int(result[key])
    if requested := result.get("requested", 0):
        for key in ("win", "clean"):
            terminal = result.get(f"terminal_{key}", result[key])
            wins = terminal * result["n"]
            result[f"terminal_{key}"] = terminal
            result[key] = wins / requested
            result[f"censored_{key}_bounds"] = [result[key], (wins + result.get("timeouts", 0)) / requested]
    return result

def party_state(st: dict) -> float:
    """Post-battle party condition (ranks survival, then remaining HP and stress): HP left - 0.5 x end stress - 0.2 x P(a hero on death's door). Survival is
    already ranked before this (clean wins, deaths)."""
    return st["hp"] - 0.5 * st.get("stress", 0.0) - 0.2 * st["deaths_door"]
