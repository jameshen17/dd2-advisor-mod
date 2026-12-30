"""Exercise public selection, care, scoring and rejection with controlled outcomes."""
import json
from types import SimpleNamespace
import unittest
from unittest.mock import patch

from fake_simulator import Battle, GameDb, unit
from dd2trainer import bossplan, combat_policy, cowardice, lock_victory, lungs
from dd2trainer.finals_scoring import unit_result
from dd2trainer.search import WorkBudget


class PolicyTest(unittest.TestCase):
    def test_rollouts_overrule_heuristic_and_preserve_action_mapping(self):
        for expected in ((1, 1), (0, 1)):
            battle = Battle(expected)
            action, stats, audit = combat_policy.choose_prepared(
                battle, GameDb(), [1.], profile="simplified", chapter="brain", simplified_samples=12)
            self.assertEqual(action, expected)
            self.assertEqual(stats["win"], 1.)
            self.assertEqual(battle.requests, [(battle.legal_actions(), 12)])
            self.assertEqual(len(audit["candidate_scores"]), 2)

    def test_reservations_count_equipped_items_and_release_for_urgent_care(self):
        from combat_reservations import combat_reservations
        from pathlib import Path
        from tempfile import TemporaryDirectory

        class Supplies:
            def combat_item_skill(self, key):
                return key

            def skill_info(self, key):
                return '{"tags":["heal"]}' if key == "salve" else None

        hero = dict(hp=21, max_hp=50, stress=1, combat_items=[dict(id="salve", quantity=1)])
        world = dict(party=[hero], inventory={"salve": 1})
        encounter = dict(m_BattleConfigurations=["road"], m_CurrentBattleConfigurationIndex=0)
        frame = dict(simulation=dict(scenario=encounter), legal_actions=[dict(action="item:salve")])
        with TemporaryDirectory() as folder:
            db = Supplies()
            def held():
                return combat_reservations(world, frame, db=db, root=folder)
            (Path(folder) / "item_data_export.Group.csv").write_text(
                "element_start,salve,Item\nm_type,combat\nelement_end\n", encoding="ascii")
            self.assertIn("item:salve", held())
            world["inventory"]["salve"] += 1
            self.assertFalse(held())
            world["inventory"].clear()
            self.assertIn("item:salve", held())
            hero["hp"] = 20
            self.assertFalse(held())
            hero.update(hp=35, stress=8)
            self.assertFalse(held())
            hero["stress"] = 0
            world["inventory"]["missing"] = 1
            with self.assertRaisesRegex(ValueError, "状态资料不完整"):
                held()

    def test_lair_healing_boundary_and_reserve(self):
        hero = unit(0, "nova")
        medicine = (combat_policy.ITEM_BASE, 0)
        moves = {(0, 1): "spark", medicine: "item:healing_consumable_1"}
        hero["hp"] = 14
        self.assertEqual(combat_policy._triage(moves, [hero])[0], medicine)
        hero["hp"] += 1
        chosen, reserved = combat_policy._triage(moves, [hero])
        self.assertIsNone(chosen)
        self.assertIn(medicine, reserved)

    def test_denial_shortlist_and_terminal_pair(self):
        battle = Battle(None)
        board = json.loads(battle.state_json())
        def probe(slot, target, count, key):
            return [[("nova", 35, 1, 1, 0, []), ("mist", [30, 9, 27][slot], 0, 1, 0, [])]] * count
        battle.probe_eyes = probe
        moves = {(0, 1): "spark", (1, 1): "rain", (2, 1): "snow"}
        with patch.object(lock_victory, "_LOCKS", {"mist"}):
            ranking = lock_victory.shortlist(battle, board, moves, {}, 9)
        self.assertEqual([a for a, _ in ranking], [(1, 1), (2, 1), (0, 1)])
        def sample(actions, size, _):
            self.assertEqual(actions, [(1, 1), (2, 1)])
            return [dict(requested=size, n=size, timeouts=0, invalid=0, win=win) for win in (.25, .75)]
        winner, _, _ = lock_victory.choose(list(moves), {}, SimpleNamespace(danger=12),
                                           WorkBudget(24), sample, ranking=ranking)
        self.assertEqual(winner, (2, 1))

    def test_cycle_rewards_preparing_a_missing_counterattack_once(self):
        hero, god, angel = unit(0, "highwayman"), unit(1, "spire"), unit(2, "wing")
        board = dict(current=0, actors=[hero, god, angel])
        def score(label):
            sample = [unit_result(a) for a in board["actors"]]
            return cowardice._cycle_pressure(god, [god, angel], [sample], board, [hero], {}, label)
        with patch.multiple(cowardice, GOD="spire", ANGEL="wing"):
            self.assertGreater(score("hwm_duelists_advance"), score("rain"))
            hero["tokens"]["riposte"] = 1
            self.assertEqual(score("hwm_duelists_advance"), score("rain"))

    def test_conditional_bonus_and_incomplete_data(self):
        condition = dict(kind="token_amount", actor="Monsters", string=bossplan.BREATH,
                         cmp="Eq", number=2, inverse=False)
        buffs = [dict(bonus=7, condition=condition)]
        db = SimpleNamespace(skill_info=lambda _: '{"damage":[3,11]}',
                             skill_profile=lambda _: json.dumps(dict(damage_buffs=buffs)))
        self.assertEqual(bossplan.exhale_bounds(db, 1), (3, 11))
        self.assertEqual(bossplan.exhale_bounds(db, 2), (10, 18))
        for broken in ([], [dict(bonus=0, condition=condition)], [dict(bonus=7, condition={})]):
            buffs[:] = broken
            with self.assertRaisesRegex(ValueError, "状态资料不完整"):
                bossplan.exhale_bounds(db, 1)
        lung = unit(1, bossplan.LUNG_IDS[0])
        self.assertEqual(bossplan.breath_need(lung), 0)
        lung["tokens"][bossplan.BREATH] = 1
        for pct in (None, 0, -1, float("nan")):
            lung["damage_break_pct"] = pct
            with self.assertRaisesRegex(ValueError, "状态资料不完整"):
                bossplan.breath_need(lung)
        lung.update(damage_break_pct=.2, break_dmg=2)
        self.assertEqual(bossplan.breath_need(lung), 5)

    def test_bleed_projection_uses_local_damage_for_mixed_effects(self):
        from dd2trainer import finals
        actor = dict(dots=[("demo", 1), ("skill_massive_bleed_dot", 5)], dot_damage=[[13, 5]])
        with patch.object(finals, "_bleed_profile", return_value=(13, 4)):
            self.assertEqual(finals._bleed(actor), 65)
        with patch.object(finals, "_bleed_profile", side_effect=ValueError("状态资料不完整")):
            with self.assertRaisesRegex(ValueError, "状态资料不完整"):
                finals._bleed(actor)

    def test_ordinary_damage_depends_on_local_skills(self):
        db = SimpleNamespace(actor_info=lambda _: '{"skills":["snow","rain","spark"]}',
                             skill_info=lambda key: json.dumps(dict(damage={
                                 "snow": [1, 5], "rain": [7, 8], "spark": [3, 15]}[key])))
        self.assertEqual(lungs.ordinary_bounds(db), (3, 15))
        db.skill_info = lambda key: None
        with self.assertRaisesRegex(ValueError, "状态资料不完整"):
            lungs.ordinary_bounds(db)
