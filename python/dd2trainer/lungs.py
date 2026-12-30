"""Prioritize breath interruption, formation and survival in Resentment."""

from collections import Counter
from dataclasses import dataclass, replace
from functools import lru_cache
from itertools import combinations, permutations, product
import json
import math
import os
from statistics import mean, median
from typing import NamedTuple

from .bossplan import LUNGS_AVOID, LUNGS_CORE, LUNG_IDS, _skill_base, breath_need, exhale_bounds
from .skill_roles import skill_role_tags
from . import _sim

FINISH_HP = 0.20
TAUNT_VETO = 0.25  # share of probe samples that self-taunt before a low hero vetoes the action
SAMPLES = 96
RISKY_BREAK = 0.90
SAFE_BREAK = 0.80
CARE_BREAK = 0.75
CRITICAL_HP = 8
REVEL_MARGIN = 3  # Extra safety margin when taking a support turn at low HP.
RELIEF_PRIORITY = (0, 0, 0, 0, 0, 0, 42, 64, 116, 165, 165)


def enabled():
    return os.environ.get("DD2_LUNGS_V2", "1") != "0"


def core_actor(state):
    return next((a for a in state["actors"] if a["id"] == LUNGS_CORE and a["alive"]), None)


def early(core):
    return core["hp"] > FINISH_HP * core["max_hp"]


class RankProfile(NamedTuple):
    rear: float
    heal: bool
    relief: bool
    core: float
    front: float


def rank_profiles(heroes, knowledge):
    """Per-hero lung damage, core damage and support available at each rank."""
    profiles = {}
    for hero, skills in heroes:
        cards = [(card, skill_role_tags(knowledge, skill, card)) for skill in skills
                 if _skill_base(skill) not in LUNGS_AVOID and (card := knowledge.skill(skill)) and card.selectable]
        profiles[hero] = {
            rank: RankProfile(
                max((c.mean_dmg for c, _ in cards if rank in c.launch and 4 in c.target and not c.friendly), default=0),
                any(rank in c.launch and c.friendly and "heal" in tags for c, tags in cards),
                any(rank in c.launch and "stress_heal" in tags for c, tags in cards),
                max((c.mean_dmg for c, _ in cards if rank in c.launch and {2, 3}.intersection(c.target)
                     and not c.friendly), default=0),
                max((c.mean_dmg for c, _ in cards if rank in c.launch and 1 in c.target and not c.friendly), default=0),
            )
            for rank in range(1, 5)
        }
    return profiles


def formation_value(ranks, profiles, jester=None, doctor=None):
    rear, heals, relief, core, _ = zip(*(profiles[h][rank] for h, rank in ranks.items()))
    return (
        min(3, ranks.get(doctor, 0)) if doctor is not None else 3,
        max(rear),
        int(jester is None or ranks.get(jester) == 3),
        sum(heals) + sum(relief),
        max((profiles[h][rank].rear for h, rank in ranks.items() if rank <= 2), default=0),
        sum(rear),
        sum(core),
    )


def formation(party, knowledge):
    ids = [h.id for h in party]
    if len(ids) < 3:
        return ids
    profiles = rank_profiles(((h.id, h.skills) for h in party), knowledge)
    jester = "jester" if "jester" in ids else None
    doctor = "plague_doctor" if "plague_doctor" in ids else None

    def value(order):
        ranks = {h: i for i, h in enumerate(order, 1)}
        return (*formation_value(ranks, profiles, jester, doctor),
                -sum(abs(ranks[h] - i) for i, h in enumerate(ids, 1)))

    return list(max(permutations(ids), key=value))


@dataclass
class Hit:
    actor: int
    action: tuple
    samples: dict[int, list[int]]
    core: float
    shifts: tuple = ()
    reliability: float = 1.0


@dataclass
class BreakPlan:
    lung: int
    hits: tuple
    chance: float

    @property
    def value(self):
        return self.chance - 0.15 * len(self.hits)


def break_probability(hits, need):
    """Convolve sampled direct-hit damage, capping totals at the remaining threshold."""
    totals = {0: 1}
    count = 1
    for samples in hits:
        updated = Counter()
        for damage, n in Counter(samples).items():
            for total, m in totals.items():
                updated[min(need, total + damage)] += n * m
        totals = updated
        count *= len(samples)
    return totals.get(need, 0) / count


def _compatible(hits, order):
    shifted = set()
    for hit in sorted(hits, key=lambda h: order[h.actor]):
        # All damage samples use the unshifted board. Do not spend a later
        # action whose launch rank (or whose own movement) was changed.
        if hit.actor in shifted or shifted.intersection(hit.shifts):
            return False
        shifted.update(hit.shifts)
    return True


def break_plans(need, hits, *, protect=False):
    plans = []
    order = {actor: i for i, actor in enumerate(hits)}
    for lung, threshold in need.items():
        # Dominated attacks cannot improve the probability of any sum. Where two attacks
        # have the same distribution, prefer spillover onto the core.
        options = {}
        for actor, moves in hits.items():
            rows = [(h, sorted(h.samples[lung])) for h in moves if any(h.samples[lung])]
            useful = []
            for hit, rolls in rows:
                if any(other.shifts == hit.shifts and all(a >= b for a, b in zip(other_rolls, rolls))
                       and (other_rolls != rolls or (other.core, other.action) > (hit.core, hit.action))
                       for other, other_rolls in rows if other is not hit):
                    continue
                useful.append(hit)
            if useful:
                options[actor] = useful
        for count in range(1, len(options) + 1):
            for group in combinations(options.values(), count):
                for combo in product(*group):
                    if not _compatible(combo, order):
                        continue
                    chance = break_probability([h.samples[lung] for h in combo], threshold)
                    chance *= math.prod(h.reliability for h in combo)
                    # When exhaling threatens a knockout, a plausible
                    # multi-hero combo is worth considering. Its opportunity
                    # cost is compared in choose_plans and the care rules.
                    if chance >= .30 and (protect or chance > .15 * count):
                        plans.append(BreakPlan(lung, combo, chance))
    return plans


def plan_order(plan):
    return (plan.chance >= SAFE_BREAK and len(plan.hits) <= 2,
            -len(plan.hits) if plan.chance >= SAFE_BREAK and len(plan.hits) <= 2 else plan.value,
            plan.chance, sum(h.core for h in plan.hits))


def choose_plans(plans, double, order=None, *, protect=False):
    if not plans:
        return ()
    def priority(plan):
        # Close probabilities at 96 samples are noisy. Prefer a plan that
        # completes sooner, before another boss action can change the board.
        delay = max(order[h.actor] for h in plan.hits) if order else 0
        if protect:
            return plan.chance - .04 * len(plan.hits) - .025 * delay, plan.chance
        stable, effort, chance, spillover = plan_order(plan)
        return stable, effort, chance - .025 * delay, spillover

    best = max(plans, key=priority)
    if not double:
        return (best,)
    first_lung = min(p.lung for p in plans)
    front = [p for p in plans if p.lung == first_lung]
    back = [p for p in plans if p.lung != first_lung]
    # Reserve a reliable first break, then assign separate actions to the other lung.
    # With no reliable break, concentrate on the best viable single one.
    if best.chance >= SAFE_BREAK or protect:
        pairs = [(a, b) for a in front for b in back
                 if (protect or max(a.chance, b.chance) >= SAFE_BREAK)
                 and not ({h.actor for h in a.hits} & {h.actor for h in b.hits})
                 and (order is None or _compatible(a.hits + b.hits, order))]
        if pairs:
            if protect:
                def protection(group):
                    both = math.prod(p.chance for p in group) if len(group) == 2 else 0
                    return sum(p.chance for p in group) + .5 * both - .025 * sum(len(p.hits) for p in group)

                return max([(best,), *pairs], key=protection)
            return max(pairs, key=lambda pair: (sum(p.chance >= SAFE_BREAK for p in pair),
                                                sum(p.value for p in pair)))
    return (best,)


def _ticks(actor, count):
    return sum(damage * min(turns, count) for damage, turns in actor["dot_damage"])


def _probes(battle, actors, hero, seed, *, future, n):
    out = {}
    for act in battle.legal_actions():
        sk, target = act
        if sk >= 128 or (future and actors[target]["team"] != "enemies"):
            continue
        skill = hero["skills"][sk]
        if _skill_base(skill) in LUNGS_AVOID:
            continue
        out[act] = [(json.loads(state)["actors"], damage)
                    for state, damage in battle.probe_skills(*act, n, seed)]
    return out


def _core_output(core, samples, ticks=2):
    index = core["index"]
    return mean(_direct_core(core, sample[index]) +
                max(0, _ticks(sample[index], ticks) - _ticks(core, ticks)) for sample, _ in samples)


def _direct_core(core, target):
    return core["hp"] - target["hp"] + int(not target["alive"] or _armor(target) < _armor(core))


def _armor(actor):
    return actor["tokens"].get("deaths_door_armor", 0)


def _can_finish(core, current, pending, heroes, probes, allowed, queue):
    if early(core):
        return False
    core_id = core["index"]
    existing = [_ticks(core, tick + 1) - _ticks(core, tick) for tick in range(queue.count(core_id) + 2)]
    best = {}
    for i in heroes:
        choices = [samples for action, samples in probes[i].items() if i != current or action in allowed]
        if not choices:
            continue
        samples = max(choices, key=lambda s: _core_output(core, s))
        targets = [s[core_id] for s, _ in samples]
        direct = median(hits[core_id] for _, hits in samples)
        dots = [median(max(0, _ticks(a, tick + 1) - _ticks(a, tick) -
                           (_ticks(core, tick + 1) - _ticks(core, tick))) for a in targets)
                for tick in range(2)]
        best[i] = (direct, dots)

    # Follow the known initiative this round. For the next round, use the same
    # relative order plus heroes that already acted. Allow two ordinary core turns.
    order = [current, *(i for i in queue if i in pending or i == core_id)]
    next_order = [i for i in order if i != core_id] + [i for i in heroes if i not in order]
    next_order = list(dict.fromkeys(next_order))
    next_order.insert(len(next_order) // 2, core_id)
    next_order.append(core_id)
    sequence = []
    added = [0] * len(existing)
    for i in order + next_order:
        if i == core_id:
            damage = existing.pop(0) + added.pop(0)
        else:
            damage, dots = best.get(i, (0, ()))
            for tick, extra in enumerate(dots[:len(added)]):
                added[tick] += extra
        sequence.append(damage)
    return _sim.lethal_sequence(core["hp"], _armor(core), sequence)


def _break_capacity(ranks, profiles, thresholds, deep):
    """Coverage of a random shallow breath and, below half HP, a deep breath."""
    def capacity(lung, group):
        field = "rear" if lung == 4 else "front"
        damage = sorted((getattr(profiles[i][ranks[i]], field) for i in group), reverse=True)
        threshold = thresholds[lung]
        # Reserve damage from a second hero when the primary is pushed or
        # blinded. A two-hit combo alone is less resilient than two shooters.
        reserve = sum(damage[1:3])
        return min(1, sum(damage[:2]) / threshold) + .25 * min(1, reserve / threshold)

    if not thresholds:
        return 0
    shallow = mean(capacity(lung, ranks) for lung in thresholds)
    if not deep or len(thresholds) != 2:
        return shallow
    front, back = sorted(thresholds)
    groups = [set(i for i, use in zip(ranks, mask) if use)
              for mask in product((False, True), repeat=len(ranks))]
    simultaneous = max(min(capacity(front, group), capacity(back, ranks.keys() - group))
                       for group in groups)
    # Two shallow choices and one deep choice are eligible until the final phase.
    return (2 * shallow + simultaneous) / 3 if deep == 1 else simultaneous


def ordinary_bounds(db):
    """Estimate a typical minimum and a worst-case maximum from ordinary attacks."""
    try:
        skills = json.loads(db.actor_info(LUNGS_CORE))["skills"]
        ranges = [json.loads(db.skill_info(skill))["damage"] for skill in skills if skill != "lungs_core_exhale"]
        hits = [(low, high) for low, high in ranges if high or low]
        if not hits or any(not 0 < low <= high or not math.isfinite(high) for low, high in hits):
            raise ValueError
        return math.floor(median(low for low, _ in hits)), math.ceil(max(high for _, high in hits))
    except (AttributeError, KeyError, TypeError, ValueError, OverflowError) as error:
        raise ValueError("状态资料不完整，无法读取普通攻击范围") from error


def rank(battle, seed=0, *, knowledge, n=SAMPLES, opening=None, status=None):
    """Return actions, ordered by priority, with the selected rule and reason."""
    state = json.loads(battle.state_json())
    actors = state["actors"]
    current = battle.current
    core = core_actor(state)
    if current is None or core is None:
        return []
    heroes = {a["index"]: a for a in actors if a["team"] == "heroes" and a["alive"] and not a["corpse"]}
    if current not in heroes:
        return []
    pending = list(dict.fromkeys(i for i in state["queue"] if i in heroes and i != current
                                 and not heroes[i]["tokens"].get("stun")))
    lungs = {a["index"] for a in actors if a["id"] in LUNG_IDS}
    need = {i: math.ceil(v) for i in lungs if (v := breath_need(actors[i])) > 0}
    exhale = {i: exhale_bounds(knowledge.db, i) for i in (1, 2)}
    ordinary_range = ordinary_bounds(knowledge.db)
    block, guard, dodge, evade, vulnerable, push_at, deep_at, always_at = knowledge.db.lung_risk_inputs()
    pct = json.loads(knowledge.db.token_info("lung_inflate") or "{}").get("remove_damage_pct")
    if not isinstance(pct, (float, int)) or not 0 < pct <= 1:
        raise ValueError("状态资料不完整，无法读取破气线")

    @lru_cache(maxsize=1024)
    def risk_for(hp, bounds, defense, avoid, exposed):
        return _sim.hit_risk(hp, bounds, defense * exposed, avoid)

    def _one_hit_risk(hero, bounds):
        if bounds is None:
            return 0.0
        tokens = hero["tokens"]
        defense = guard if tokens.get("block_plus") else block if tokens.get("block") else 1
        avoid = evade if tokens.get("dodge_plus") else dodge if tokens.get("dodge") else 0
        return risk_for(hero["hp"], bounds, defense, avoid, vulnerable if tokens.get("vulnerable") else 1)

    def _breath_risk(hero, chances, exhale):
        if not chances:
            return 0
        remaining = [1 - chance for chance in chances]
        if len(remaining) == 1:
            return remaining[0] * _one_hit_risk(hero, exhale[1])
        a, b = remaining
        return ((a * (1 - b) + b * (1 - a)) * _one_hit_risk(hero, exhale[1])
                + a * b * _one_hit_risk(hero, exhale[2]))

    exposure = exhale.get(len(need))
    late = not early(core)
    acting = [current]
    if late:
        acting.extend(i for i in heroes if i != current)
    elif need:
        acting.extend(pending)
    me = heroes[current]
    profiles = rank_profiles(((i, h["skills"]) for i, h in heroes.items()), knowledge)
    jester = next((i for i, h in heroes.items() if h["id"] == "jester"), None)
    hellion = next((i for i, h in heroes.items() if h["id"] == "hellion"), None)
    doctor = next((i for i, h in heroes.items() if h["id"] == "plague_doctor"), None)

    def ranks(board):
        return {i: board[i]["rank"] for i in heroes if board[i]["rank"]}

    def harms_position(after, before):
        if doctor in before and after.get(doctor, before[doctor]) < min(3, before[doctor]):
            return True
        if jester in before and after.get(jester) == 1 and before[jester] > 1:
            return True
        if hellion in before and after.get(hellion, before[hellion]) > max(2, before[hellion]):
            return True
        for i, old_rank in before.items():
            new_rank = after.get(i, old_rank)
            old, new = profiles[i][old_rank], profiles[i][new_rank]
            lost_attack = max(old.rear, old.core, old.front) > 0 and max(new.rear, new.core, new.front) == 0
            if old.heal and not new.heal or lost_attack:
                return True
        return any(any(getattr(profiles[i][r], lung) > 0 for i, r in before.items())
                   and not any(getattr(profiles[i][r], lung) > 0 for i, r in after.items())
                   for lung in ("rear", "front"))

    before = ranks(actors)
    thresholds = {actors[i]["rank"]: math.ceil(pct * actors[i]["max_hp"]) for i in lungs if actors[i]["alive"]}
    def recovery(after, projected_hp):
        """(structural gain, opening-rank gain) of a formation change."""
        if after.keys() != before.keys():
            return 0, 0
        deep = 0 if projected_hp > deep_at * core["max_hp"] else 2 if projected_hp <= always_at * core["max_hp"] else 1
        destination = _break_capacity(after, profiles, thresholds, deep)
        origin = _break_capacity(before, profiles, thresholds, deep)
        gain = 12 * (destination - origin)
        gain += sum(4 * (profiles[i][after[i]].heal - profiles[i][before[i]].heal)
                    + (4 if high_stress else 2)
                    * (profiles[i][after[i]].relief - profiles[i][before[i]].relief) for i in before)
        back = 0
        if opening is not None:
            back = sum(int(opening.get(heroes[i]["id"]) == after[i])
                       - int(opening.get(heroes[i]["id"]) == before[i]) for i in before)
        return gain, back
    probes = {i: _probes(battle if i == current else battle.preview_hero(i), actors, heroes[i],
                         seed + i * 104729, future=i != current, n=n) for i in acting}
    core_id = core["index"]
    high_stress = any(h["stress"] >= 8 for h in heroes.values())
    dry = lungs - need.keys()
    # The game has a pass button even when the simulator omits passing from its
    # candidate list. Keep it ahead of every vetoed action.
    rows = {(255, 0): ((255, 0), -100, "other", "跳过")}
    allowed = {}
    current_probes = probes[current]
    for action, samples in current_probes.items():
        skill = _skill_base(me["skills"][action[0]])
        damage = _core_output(core, samples)
        wet = any(any(hits[i] > 0 for i in need) for _, hits in samples)
        harms = any(harms_position(ranks(sample), before) for sample, _ in samples)
        dry_only = not wet and (
            (action[1] in dry and not any(_direct_core(core, s[core_id]) > 0 for s, _ in samples))
            or (actors[action[1]]["team"] == "enemies" and damage <= 0))
        low = me["hp"] <= max(CRITICAL_HP, 0.4 * me["max_hp"])
        revel_risk = skill == "hel_raucous_revelry" and me["hp"] <= max(
            CRITICAL_HP + REVEL_MARGIN, 0.4 * me["max_hp"])
        # Ignore isolated self-taunts in the sample distribution.
        taunt_risk = low and mean(
            s[current]["tokens"].get("taunt", 0) > me["tokens"].get("taunt", 0) for s, _ in samples) >= TAUNT_VETO
        if harms or dry_only or revel_risk or taunt_risk:
            rows[action] = (action, -200, "veto", "站位、自伤、低血嘲讽或无有效伤害")
        else:
            allowed[action] = damage

    for action in battle.legal_actions():
        if action[0] == 255:
            rows[action] = (action, -100, "other", "跳过")
        elif action[0] < 128 and action not in current_probes:
            rows[action] = (action, -200, "veto", "肺战禁用此招")

    finish = _can_finish(core, current, pending, heroes, probes, allowed, state["queue"])

    ordinary_turns = max(0, state["queue"].count(core["index"]) -
                         state.get("end_round_turns", []).count(core["index"]))
    first_core = state["queue"].index(core["index"]) if ordinary_turns else len(state["queue"])
    exposed = set(state["queue"][first_core + 1:])
    # A core hit can itself unlock Dying Light before the reserved breaker
    # acts. Check that threshold against the predicted HP as well.
    lowest_core_hp = min((s[core_id]["hp"] - _ticks(s[core_id], 1)
                          for action in allowed for s, _ in current_probes[action]), default=core["hp"])
    can_knock_back = lowest_core_hp <= push_at * core["max_hp"]

    def collect_hits(actor_probes, formation):
        hits = {}
        for i, options in actor_probes.items():
            hits[i] = []
            if i not in formation:
                continue
            for action, samples in options.items():
                if i == current and action not in allowed:
                    continue
                if any(harms_position(ranks(s), formation) for s, _ in samples):
                    continue
                damage = {lung: [direct[lung] for _, direct in samples] for lung in need}
                if any(any(d) for d in damage.values()):
                    shifts = tuple(j for j in formation if any(s[j]["rank"] != formation[j] for s, _ in samples))
                    # A queued attack can be spoiled by Dying Light pushing a
                    # front hero out of launch rank before their turn.
                    card = knowledge.skill(heroes[i]["skills"][action[0]])
                    rank_now = formation[i]
                    can_be_pushed = (i != current and i in exposed and rank_now <= 2
                                     and can_knock_back and card is not None
                                     and min(len(heroes), rank_now + 2) not in card.launch
                                     and not heroes[i]["tokens"].get("immobilize"))
                    # Blind and weak can also spoil a queued breaker. Reserve
                    # less than the unmodified probe probability behind a core turn.
                    reliability = (.8 if can_be_pushed else .85) if i != current and i in exposed else 1.0
                    hits[i].append(Hit(i, action, damage, _core_output(core, samples), shifts, reliability))
        return hits

    def select(plans, hits):
        return choose_plans(plans, len(need) == 2, {actor: i for i, actor in enumerate(hits)},
                            protect=bool(low_hp))

    def chances(plans):
        by_lung = {p.lung: p.chance for p in plans}
        return tuple(by_lung.get(lung, 0.0) for lung in sorted(need))

    def risk(board, probabilities):
        # The core can also hit a low hero on a normal turn even when the
        # breath is broken. Approximate one target per turn across the party.
        # An extra breath is costly even when it sends nobody to Death's Door.
        total = .4 * sum(1 - p for p in probabilities)
        for h in board.values():
            ordinary = .95 * _one_hit_risk(h, ordinary_range) / len(board)
            ordinary = 1 - (1 - ordinary) ** ordinary_turns
            total += (1 - (1 - ordinary) * (1 - _breath_risk(h, probabilities, exhale))) * (
                2 if h["deaths_door"] else 1)
        return total

    low_hp = {i for i, h in heroes.items() if need and (h["deaths_door"] or _one_hit_risk(h, exposure) >= .5)}
    hits = collect_hits({i: probes[i] for i in [current, *pending]}, before) if need else {}
    plans = break_plans(need, hits, protect=bool(low_hp))
    selected = select(plans, hits)
    remaining = select([p for p in plans if all(h.actor != current for h in p.hits)], hits)
    shifted_hits = {}

    def hits_after(formation):
        key = tuple(sorted(formation.items()))
        if key not in shifted_hits:
            # Re-probe attacks on the new board. Moving a hero does not
            # necessarily change which hits are legal or how hard they land.
            lineup = sorted(formation, key=formation.get)
            options = {}
            if need:
                for i in pending:
                    preview = battle.preview_hero(i, lineup)
                    if preview is not None:
                        options[i] = _probes(preview, actors, heroes[i], seed + i * 104729, future=True, n=n)
            shifted_hits[key] = collect_hits(options, formation)
        return shifted_hits[key]

    if len(selected) < len(need):
        for hit in hits[current]:
            if not hit.shifts:
                continue
            formations = {tuple(sorted(ranks(s).items())) for s, _ in probes[current][hit.action]}
            if len(formations) != 1:
                continue
            formation = dict(next(iter(formations)))
            if formation.keys() != before.keys():
                continue
            # The first strike already applied its movement. Use the observed
            # first-hit rolls, then sample the other heroes from their new ranks.
            followups = {current: [replace(hit, shifts=())], **hits_after(formation)}
            candidates = break_plans(need, followups, protect=bool(low_hp))
            branch = select(candidates, followups)
            if len(branch) == len(need) and any(h.actor == current for p in branch for h in p.hits):
                if len(selected) < len(need) or math.prod(chances(branch)) > math.prod(chances(selected)):
                    selected = branch
                    plans.extend(p for p in branch if any(h.actor == current for h in p.hits))
    coverage_floor = RISKY_BREAK if any(h["hp"] <= CRITICAL_HP for h in heroes.values()) else SAFE_BREAK
    remaining_chance = chances(remaining)
    covered = len(remaining) == len(need) and math.prod(remaining_chance) >= coverage_floor
    assigned = {h.action: p for p in selected for h in p.hits if h.actor == current}
    no_plan = len(selected) < len(need)
    if status is not None:
        status["no_break_plan"] = no_plan and not finish
        status["break_chances"] = {actors[i]["rank"]: p for i, p in zip(sorted(need), chances(selected))}
    breakers = {h.actor for p in selected for h in p.hits}
    plan_chance = chances(selected)
    risky = bool(low_hp and (no_plan or math.prod(plan_chance) < RISKY_BREAK))
    unbreakable = no_plan and not finish
    baseline_risk = risk(heroes, plan_chance)
    committed = any(round(p.chance * 100) >= CARE_BREAK * 100 and any(h.actor == current for h in p.hits)
                    for p in selected)
    threatened = {i for i, h in heroes.items() if need and _one_hit_risk(h, exposure) >= .25}
    near_certain_knockouts = sum(_one_hit_risk(h, exhale[1]) >= .95 for h in heroes.values())
    shifted_plans = {tuple(sorted(before.items())): remaining}

    def plans_after(formation):
        key = tuple(sorted(formation.items()))
        if key not in shifted_plans:
            followups = hits_after(formation)
            shifted_plans[key] = select(break_plans(need, followups, protect=bool(low_hp)), followups)
        return shifted_plans[key]

    if unbreakable:
        rows[255, 0] = ((255, 0), -85, "survive", "充气但无破气方案，先保血")
    current_hits = {h.action: h for h in hits.get(current, ())}
    best_core = max(allowed.values(), default=0)
    alternatives = {}
    for plan in sorted(plans, key=lambda p: p.chance):
        for hit in plan.hits:
            if hit.actor == current:
                alternatives[hit.action] = plan
    for action, damage in allowed.items():
        samples = current_probes[action]
        skill = me["skills"][action[0]]
        card = knowledge.skill(skill)
        tags = skill_role_tags(knowledge, skill, card) if card else set()
        limit = (json.loads(knowledge.db.skill_profile(skill) or "null") or {}).get("limit", 0)
        after = [ranks(s) for s, _ in samples]
        movement = all(before != r and r.keys() == before.keys() for r in after)
        formations = [tuple(sorted(r.items())) for r in after]
        by_formation = {r: chances(plans_after(dict(r))) if dict(r).keys() == before.keys()
                        else remaining_chance for r in set(formations)}
        outcomes = [by_formation[r] for r in formations]
        distinct_outcomes = set(outcomes)
        still_covered = all(math.prod(p) >= coverage_floor for p in distinct_outcomes)
        keeps_breakers = all(all(new + .02 >= old for new, old in zip(p, remaining_chance))
                             for p in distinct_outcomes)
        after_risk = mean(risk({i: s[i] for i in heroes}, p) for (s, _), p in zip(samples, outcomes))
        # The ordinary attacks and the independent damage samples only give
        # approximate risks. Keep healing on a close comparison, except when
        # it leaves several heroes exposed to a formerly reliable single break.
        margin = .12
        if assigned and len(need) == 1 and near_certain_knockouts >= 2 and plan_chance[0] >= RISKY_BREAK:
            margin = -.2 if max(p[0] for p in outcomes) < SAFE_BREAK else -.1
        can_drop_plan = not need or after_risk <= baseline_risk + margin
        enables_break = bool(movement and need and min(math.prod(p) for p in outcomes) >= .30
                             and math.prod(plan_chance) < .30)
        score, tag, reason = (30 + damage, "core", "打核心") if damage > 0 else (0, "other", "辅助动作")
        if action in assigned:
            p = assigned[action]
            score, tag, reason = 140 + damage, "break", f"{len(p.hits)} 人破气方案，成功率约 {p.chance:.0%}"
        elif damage <= 0 and action in current_hits:
            score, tag, reason = -95, "other", "这次攻击未分配到可行的破气方案"
        if finish and damage > 0:
            immediate = mean(not s[core_id]["alive"] for s, _ in samples) >= RISKY_BREAK
            finish_score = 132 + min(damage, 20) if risky and not immediate else 300 + damage
            score, tag, reason = finish_score, "finish", "L0：两回合伤害及持续伤害足以收割核心"
        elif unbreakable and action not in assigned:
            # Protective actions outrank ordinary damage when an interruption is impossible.
            hit = current_hits.get(action)
            # A weak core hit is expendable if this strike can help reach
            # the remaining threshold. If nobody else can follow up, demand
            # at least one roll that breaks the breath outright.
            progress = max((
                mean(min(need[lung], roll) for roll in hit.samples[lung]) / need[lung]
                for lung, chance in zip(sorted(need), plan_chance)
                if chance == 0 and max(hit.samples[lung]) > 0 and (
                    max(hit.samples[lung]) >= need[lung]
                    or any(any(h.samples[lung]) for i in pending
                           if i not in hit.shifts and i not in breakers for h in hits[i]))
            ), default=0) if hit and best_core <= 6 else 0
            if progress:
                score, tag, reason = 40 + 10 * progress + damage, "chip", "核心伤害低，先打充气肺推进破气"
            elif damage > 0:
                reason = "充气但无破气方案，没有保血动作时打核心"
            else:
                score, tag, reason = -95, "survive", "充气但无破气方案，先保血"
        if any(r != before for r in after) and action not in assigned and not keeps_breakers and not finish:
            score, tag, reason = -105, "other", "移动会取消队友剩余的破气方案"
        if enables_break and not finish and action not in assigned:
            score, tag, reason = 145, "move", "换位后队友可以在本回合破气"
            if status is not None:
                status["break_chances"] = {actors[i]["rank"]: p
                                           for i, p in zip(sorted(need), min(outcomes, key=math.prod))}
                status["no_break_plan"] = False
        if action not in assigned and movement and keeps_breakers:
            # Project only this action and the core's remaining ticks. The
            # random front/back choice isn't observable before round start.
            projected_hp = core["hp"] - damage - _ticks(core, ordinary_turns)
            gains = [recovery(dict(r), projected_hp) for r in set(formations)]
            gain = min(a + b for a, b in gains)
            structural = min(a for a, _ in gains) > 0
            loses_urgent_relief = any(
                profiles[i][before[i]].relief and not profiles[i][r[i]].relief
                for r in after for i in before if high_stress)
            if gain > 0 and (not covered or still_covered) and not loses_urgent_relief:
                # Prioritize moves that restore coverage over cosmetic formation changes.
                value = (24 if late else 100 if structural else 40) + min(10, gain) + damage / 10
                if value > score:
                    score, tag, reason = value, "move", "调整整队站位，为下一轮破气准备"
            elif gain < 0 and tag == "core":
                # Penalize losing coverage when no interruption is available.
                score = -95 if unbreakable else score - 30
        if action not in assigned:
            total_relief = 0
            for i, h in heroes.items():
                healed = (mean(max(0, s[i]["hp"] - h["hp"]) for s, _ in samples)
                          if tags & {"heal", "self_heal"} else 0)
                relieved = (mean(max(0, h["stress"] - s[i]["stress"]) for s, _ in samples)
                            if tags & {"stress_heal", "self_stress"} else 0)
                total_relief += relieved
                one_hit = _one_hit_risk(h, exposure)
                urgent = h["hp"] <= CRITICAL_HP or h["deaths_door"] or i in low_hp
                can_heal = healed > 0 and (urgent or not limit) and (
                    i != current or not late or unbreakable or risky)
                healing_window = not selected or still_covered or can_drop_plan
                # Demand a clear team risk improvement if healing gives up a
                # reliable break. This can happen even with two threatened
                # heroes if the plan leaves one breath and that breath alone
                # would almost certainly knock out the treatment target.
                exposed_after_break = no_plan and _one_hit_risk(h, exhale[1]) >= .95
                can_save = (can_heal and (threatened == {i} or exposed_after_break)
                            and after_risk < baseline_risk - .12
                            and mean(_one_hit_risk(s[i], exposure) == 0 for s, _ in samples) >= .30)
                heal_allowed = not committed or still_covered or can_save
                if can_heal and heal_allowed and urgent and healing_window and can_drop_plan:
                    value = 170 + 12 * h["deaths_door"] + 8 * one_hit + (i in breakers) - h["hp"] / 4
                    if value > score:
                        score, tag, reason = value, "heal", "先救死门或一击内的关键英雄"
                elif can_heal and heal_allowed and (still_covered or unbreakable) and can_drop_plan and h["hp"] < .4 * h["max_hp"] and score < 76:
                    score, tag, reason = 76, "heal", "先回到安全血线"
                # Compare the same breath coverage on both sides. A positional
                # change earns its points through the movement rules above.
                if (unbreakable or risky) and after_risk < baseline_risk - .02 and (heal_allowed or not healed):
                    protected = mean(_breath_risk(h, p, exhale) - _breath_risk(s[i], p, exhale)
                                     for (s, _), p in zip(samples, outcomes))
                    value = (164 if i in low_hp else 120) + 5 * (baseline_risk - after_risk)
                    if protected > .02 and value > score:
                        score, tag, reason = value, "heal" if healed else "guard", "降低摧破之息下的倒地风险"
                # A guard covers ordinary single-target attacks, but cannot
                # intercept exhale when the guardian is also in its target list.
                guard_tokens = ("guard", "guarded")
                if (unbreakable and tags & {"guard"} and h["hp"] <= CRITICAL_HP
                        and me["hp"] > CRITICAL_HP
                        and any(any(s[i]["tokens"].get(t, 0) > h["tokens"].get(t, 0)
                                    for t in guard_tokens) for s, _ in samples) and score < 108):
                    score, tag, reason = 108, "guard", "守护低血队友免受普通单体攻击"
                relief = RELIEF_PRIORITY[min(h["stress"], 10)]
                if assigned and h["stress"] >= 9:
                    relief = 116
                if relieved > 0 and relief > 0 and relief + relieved > score:
                    score, tag, reason = relief + relieved, "relief", "降低崩溃风险"
            if tag in {"guard", "heal", "relief"}:
                score += min(.5, .05 * total_relief)
        if late and tag == "other" and damage <= 0:
            score, reason = -110, "收割阶段没有核心输出"
        rows[action] = (action, score, tag, reason)
    if status is not None:
        status["care"] = [action for action, _ in sorted(alternatives.items(),
                                                        key=lambda item: -item[1].chance)]
    return sorted(rows.values(), key=lambda row: -row[1])
