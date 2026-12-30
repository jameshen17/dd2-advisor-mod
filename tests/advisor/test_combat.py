import unittest
import json
import os
from pathlib import Path
from combat import descriptor, stages
from sample import frame
from synthetic_fixtures import advancing_attack
from observation import validate
from protocol import decode, encode
from reasons import attrition_explanation, explanation_for, forecast


class FakeBattle:
    def legal_actions(self):
        return [(1, 1), (2, 1)]

    def action_labels(self):
        return ["strike", "riposte"]

    def area_action_targets(self, skill, target):
        return None

    def heuristic_scores(self, weights, samples, seed):
        return [((1, 1), 1), ((2, 1), 2)]

    def rollouts(self, moves, weights, **kwargs):
        assert kwargs["n"] == 4 and kwargs["threads"] == 1
        return [dict(n=4, clean=float(move[0] == 2), win=1, deaths=0) for move in moves]


class FakeSim:
    weights = []
    db = None

    def __init__(self):
        self.db = self

    def skill_info(self, action):
        return '{"multi":false,"move":false,"selectable":true}'

    def prepare(self, row):
        return FakeBattle(), [11, 22], None, None, None, None, {"items": []}

    def plan(self, row, *, memory, live=True, excluded_actions=(), chapter=None, on_pick=None, on_preview=None,
             include_immediate=False, allow_action_gaps=False):
        assert not memory and live and include_immediate and allow_action_gaps
        memory["would_be_speculative"] = True
        return dict(arguments=command(row, "strike"), search_playouts=40,
                    rollouts=dict(n=80.0, win=.72, clean=.61, any_death=.25))


def command(row, skill):
    return dict(expected_turn=row["turn_key"], actor=11, target=22, skill=skill)


def mapper(row, db, ids, moves, labels):
    return {move: [command(row, skill)] for move, skill in zip(moves, labels)}, {}


class CombatTest(unittest.TestCase):
    def test_action_gap_keeps_only_the_shared_action(self):
        from contextlib import redirect_stderr
        from io import StringIO
        from simulator_policy import NeedReview, Simulator

        obs = frame()
        sim = FakeSim()
        error = StringIO()
        with redirect_stderr(error):
            mapped, gaps = Simulator.live_actions(sim, obs, FakeBattle(), [11, 22], allow_action_gaps=True)
            self.assertEqual(mapped, {(1, 1): [command(obs, "strike")]})
            self.assertEqual(gaps["sim_only"], [("riposte", 22)])
            with self.assertRaises(NeedReview):
                Simulator.live_actions(sim, obs, FakeBattle(), [11, 33], allow_action_gaps=True)
        self.assertIn(obs["turn_key"], error.getvalue())
        view = descriptor(sim, obs, validate(obs), command(obs, "strike"), "final",
                          {"advisor_partial_actions": True})
        self.assertTrue(view["partialActions"])

    def test_attrition_reason_requires_numeric_comparative_evidence(self):
        baseline = {"hp": .45, "stress": .7}
        chosen = {"hp": .55, "stress": .65}
        plan = {"attrition": {"initial": (1, 0), "risks": [.72, .68], "refined": [
            {"action": (1, 0), "rollouts": baseline},
            {"action": (2, 0), "rollouts": chosen},
        ]}}
        self.assertEqual(attrition_explanation(plan),
                         ("整体风险更低", "战后血量 +10%、压力 −0.5"))
        chosen.update(hp=.40)
        self.assertEqual(attrition_explanation(plan)[1], "战后血量 −5%、压力 −0.5")
        plan["attrition"]["risks"] = [.72, .76]
        chosen.update(hp=float("nan"), stress=.75)
        self.assertIsNone(attrition_explanation(plan))

    def test_finals_reasons_describe_the_selected_action(self):
        class Db:
            def skill_info(self, skill):
                return '{"damage":[3,5]}' if skill == "strike" else None

            def skill_profile(self, skill):
                return '{"lists":{"target_effects":[{"heal_percent":0.2}]}}' if skill == "heal" else None

        obs = frame()
        obs["teams"][1]["actors"][0]["type_ids"] = ["boss_body_failure_hwm"]
        boss = {**obs["teams"][1]["actors"][0], "id": 33, "type_ids": ["boss_body_phase3"]}
        obs["teams"][1]["actors"].append(boss)
        for phase in ("phantom", "arms", "blam"):
            plan = {"mode": "finals", "rules": [(phase, 0, "优先击杀幻影")]}
            for skill, target, expected in (
                ("strike", 22, "打决斗幻影"), ("strike", 33, "集中打首领"),
                ("heal", 11, "回血"), ("hwm_move", 11, "调整站位"),
                ("pass", 11, "跳过这一手"), ("item:bandages", 11, "止血")):
                with self.subTest(phase=phase, skill=skill, target=target):
                    row = dict(forced=False, action=skill, skill=skill)
                    self.assertIn(expected, explanation_for(Db(), obs, row, target, plan, None, None)[1])
        self.assertIn("奖励技", explanation_for(None, {}, dict(forced=True, skill="failure_ult_flg"),
                                                 33, {}, None, None)[1])

    def test_stages_authorizes_only_the_single_verified_forced_reward(self):
        from simulator_policy import NeedReview, Simulator, map_actions

        class RewardBattle(FakeBattle):
            def legal_actions(self):
                return [(1, 1)]

            def action_labels(self):
                return ["failure_ult_hwm -> boss_body_phase3"]

        class RewardSim(FakeSim):
            def plan(self, obs, **kwargs):
                mapped, _ = Simulator.live_actions(self, obs, RewardBattle(), [11, 22],
                                                    allow_action_gaps=kwargs["allow_action_gaps"])
                return dict(arguments=mapped[(1, 1)][0], mode="finals")

        for skills, target, succeeds in (
            (["failure_ult_hwm"], 22, True),
            (["failure_ult_hwm", "failure_ult_flg"], 22, False),
            (["unknown_forced"], 22, False),
            (["failure_ult_unknown"], 22, False),
            (["failure_ult_hwm"], 11, False),
        ):
            with self.subTest(skills=skills, target=target):
                obs = frame()
                obs["legal_actions"] = [dict(action=skill, skill=skill, forced=True, targets=[target])
                                        for skill in skills]
                if succeeds:
                    result, = stages(RewardSim(), obs, map_actions)
                    self.assertEqual(result["stage"], "final")
                    self.assertEqual(result["skill"], skills[0])
                    self.assertEqual(result["reason"], "forced")
                else:
                    with self.assertRaisesRegex(NeedReview, "no verified executable action"):
                        list(stages(RewardSim(), obs, map_actions))

    def test_attrition_summary_and_detail_travel_separately(self):
        row = frame()
        plan = dict(mode="simplified", rollouts=dict(n=64, win=1.0), search_playouts=96,
                    attrition=dict(initial=(1, 0), risks=[.72, .68], refined=[
                        dict(action=(1, 0), rollouts=dict(hp=.8, stress=.55)),
                        dict(action=(2, 0), rollouts=dict(hp=.658, stress=.469)),
                    ]))
        advice = descriptor(FakeSim(), row, validate(row), command(row, "strike"), "final", plan)
        envelope = dict(advice, v=1, session="test", key="test", epoch=1, ping=1)
        message = decode(encode(envelope))
        self.assertEqual(message["explanation"], "整体风险更低")
        self.assertEqual(message["explanationDetail"], "战后血量 −14.2%、压力 −0.81")

    def test_uses_decision_rollout_mean_with_its_own_sample_count(self):
        sampled = dict(search_playouts=640, forecast_playouts=300, rollouts=dict(n=80., win=0.0))
        self.assertEqual(forecast(sampled, False), dict(samples=80, win=0.0))
        self.assertIsNone(forecast(sampled, True))
        self.assertEqual(forecast(dict(sampled, search_playouts=0), False), dict(samples=80, win=0.0))
        self.assertIsNone(forecast(dict(sampled, rollouts=dict(n=80.5, win=.72)), False))

    def test_only_final_forecast(self):
        row = frame()
        row["legal_actions"].append(dict(action="riposte", skill="riposte", targets=[22], forced=False))
        sim = FakeSim()
        for _ in range(2):
            final, = stages(sim, row, mapper)
            self.assertEqual(final["skill"], "strike")
            self.assertEqual(final["forecast"], dict(samples=80, win=.72, clean=.61, anyDeath=.25))
            self.assertEqual(final["reason"], "unclear")

    def test_incomplete_and_forced(self):
        row = frame()
        with self.assertRaises(KeyError):
            list(stages(FakeSim(), {**row, "simulation": {}}, mapper))
        row["legal_actions"][0]["forced"] = True
        result, = stages(FakeSim(), row, mapper)
        self.assertEqual(result["reason"], "forced")
        self.assertNotIn("forecast", result)

    def test_item_forecast_is_text_only(self):
        row = frame()
        row["legal_actions"][0].update(action="item:powder", skill="powder")
        plan = dict(policy="combat.battle_item_choice", rollouts=dict(n=16., win=.625))
        result = descriptor(FakeSim(), row, validate(row), command(row, "item:powder"), "final", plan)
        self.assertTrue(result["item"])
        self.assertEqual(result["action"], "item:powder")
        self.assertEqual(result["forecast"], dict(samples=16, win=.625))
        self.assertEqual(result["reason"], "unclear")

    def test_read_inventory_sums_stacks_and_never_guesses_a_chapter(self):
        from decision_entry import reservation_world, resolve, UnsupportedChapter
        row = frame()
        row["simulation"]["context"]["items"] = [["spring_water", 1], ["spring_water", 2]]
        self.assertEqual(reservation_world(row)["inventory"], {"spring_water": 3})
        self.assertEqual(reservation_world(row, conservative=True)["inventory"], {})
        row["simulation"]["context"]["ctx"]["boss"] = "unknown_confession"
        with self.assertRaises(UnsupportedChapter):
            resolve(FakeSim(), row)

    def test_item_telemetry_is_not_shown_to_players(self):
        row = frame()
        row["legal_actions"][0].update(action="item:powder", skill="powder")
        decision = descriptor(FakeSim(), row, validate(row), command(row, "item:powder"), "final",
                              {"item_reason": "clean 1.00->1.00", "mode": "item"})
        self.assertNotIn("clean", decision["explanation"])
        variants = (("mountain_boss_lungs", False), ("mountain_boss_brain", True))
        for configuration, is_lock in variants:
            with self.subTest(configuration=configuration):
                plan = {"item_reason": "clean 1.00->1.00", "mode": "item", "configuration": configuration}
                result = descriptor(FakeSim(), row, validate(row), command(row, "item:powder"), "final", plan)
                self.assertEqual(result.get("lockDecision", False), is_lock)
                self.assertEqual(result["explanation"], "用道具胜率更高" if is_lock else "这一手用道具更好")

    def test_group_target_markers_do_not_guess_random_targets(self):
        from pathlib import Path
        from tempfile import TemporaryDirectory
        row = frame()
        row["teams"][1]["actors"].append(dict(row["teams"][1]["actors"][0], id=23, rank=2))
        row["legal_actions"][0]["targets"] = [22, 23]
        sim = FakeSim()
        sim.db.skill_info = lambda _: '{"multi":true,"move":false,"selectable":true}'
        plan = {"mode": "live"}
        with TemporaryDirectory() as local:
            sim.rules_root = local
            source = Path(local) / "rules.csv"
            source.write_text("element_start,strike,ActorDataSkill\nm_MultiHitTargetLimit,1\nelement_end\n")
            limited = descriptor(sim, row, validate(row), command(row, "strike"), "final", plan)
            self.assertEqual((limited["targetKind"], limited["targetIds"]), ("area", []))
        with TemporaryDirectory() as local:
            sim.rules_root = local
            unlocked = descriptor(sim, row, validate(row), command(row, "strike"), "final", plan)
            self.assertEqual((unlocked["targetKind"], unlocked["targetIds"]), ("enemies", [22, 23]))

    def test_alternate_keeps_paired_sample_cohort_and_localized_target(self):
        from dd2trainer.rollout_comparisons import capture_comparisons, next_option, remember
        row = frame()
        row["teams"][1]["actors"].append(dict(row["teams"][1]["actors"][0], id=23, rank=2))
        row["legal_actions"][0]["targets"] = [22, 23]
        choice = command(row, "strike")
        other = {**choice, "target": 23}
        preferred = dict(n=20, requested=20, win=.7, clean=.6, deaths=0)
        compared = dict(n=20, requested=20, win=.6, clean=.5, deaths=0)
        unrelated = dict(n=20, requested=20, win=.9, clean=.9, deaths=0)
        with capture_comparisons() as batches:
            remember([1, 2], [preferred, compared])
            remember([3, 4], [unrelated, dict(unrelated)])
        self.assertIs(next_option(batches, 1, preferred)[1], compared)
        self.assertIsNone(next_option(batches, 1, dict(preferred)))

        class Labels:
            def actor(self, unit):
                return "Enemy"

            def skill(self, name, item=False):
                return "Strike"

        plan = {"mode": "simplified", "rollouts": preferred,
                "advisor_runner_up": {"arguments": other, "win": .6}}
        drawn = descriptor(FakeSim(), row, validate(row), choice, "final", plan, Labels())
        self.assertEqual(drawn["target"], 22)
        self.assertEqual(drawn["alternate"], {"skillName": "Strike", "targetName": "2 \u53f7 Enemy", "win": .6})
    def test_reason_requires_an_observed_effect_for_the_at_risk_hero(self):
        class Db:
            def skill_profile(self, _):
                return '{"lists":{"to_performer":[{"heal_amount":4}]}}'
        row = frame()
        actor = row["teams"][0]["actors"][0]
        actor.update(deaths_door=True, hp=0)
        action = row["legal_actions"][0]
        changed = {"11": {"alive": True, "hp": 4}}
        code, why = explanation_for(Db(), row, action, 11, {"immediate": [changed]}, None, None)
        self.assertEqual((code, why), ("rescue", "在死亡之门，先治疗"))
        unchanged = {"11": {"alive": True, "hp": 0}}
        code, _ = explanation_for(Db(), row, action, 11, {"immediate": [unchanged]}, None, None)
        self.assertEqual(code, "unclear")

    def test_pass_reports_unclear_reason_instead_of_outcome_metric(self):
        row = frame()
        action = dict(action="pass", skill="pass", forced=False)
        self.assertEqual(explanation_for(FakeSim(), row, action, 11, {}, {"win": 1, "clean": .96}, None),
                         ("unclear", "按当前局面选出"))

    def test_synthetic_advance_reports_verified_damage_despite_repositioning(self):
        self.check_advancing_attack(advancing_attack())

    def check_advancing_attack(self, sample):

        class Db:
            def skill_profile(self, _):
                return '{"lists":{"performer":[{"move_by":-1}]}}'

        actor = str(sample["active_actor"])
        target = str(sample["target"])
        plan = {"immediate": [
            {actor: {"rank": sample["actor_rank_after"]}, target: {"hp": hp, "alive": True}}
            for hp in sample["target_hp_after"]
        ]}
        reason, explanation = explanation_for(Db(), sample, sample["row"], sample["target"], plan, None, None)
        self.assertEqual(reason, "damage")
        self.assertIn("3.0", explanation)
        for state in plan["immediate"]:
            state[target]["hp"] = 7
        reason, explanation = explanation_for(Db(), sample, sample["row"], sample["target"], plan, None, None)
        self.assertEqual(reason, "formation")
        self.assertIn("3", explanation)
        self.assertIn("2", explanation)
