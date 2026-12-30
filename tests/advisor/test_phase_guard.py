"""Fake-probe inputs exercise the same entry point as the compute worker."""
from contextlib import redirect_stderr
from io import StringIO
import json
from unittest import TestCase
from unittest.mock import patch

from combat import stages
from phase_guard import checked_frame
from sample import frame
from test_combat import FakeSim, mapper


class Simulator(FakeSim):
    rules_root = "fixture"

    def __init__(self):
        super().__init__()
        self.local = {}

    def actor_info(self, name):
        return json.dumps({"death_phase": self.local.get(name)})


class PhaseGuard(TestCase):
    def setUp(self):
        self.sim = Simulator()
        self.frame = frame()
        self.actor = self.frame["teams"][1]["actors"][0]
        self.actor["type_ids"] = ["boss_arms_phase1"]
        self.links = self.frame["simulation"]["death_phases"] = {}
        self.log = StringIO()

    def expect_block(self, reason):
        early, plans = [], []
        with patch.object(self.sim, "plan", side_effect=AssertionError("unsafe rollout")), redirect_stderr(self.log):
            rows = list(stages(self.sim, self.frame, mapper, early=early.append, evidence=plans.append))
        self.assertEqual(rows, [{"type": "blocked", "reason": "phase_" + reason}])
        self.assertEqual((early, plans), ([], []))
        self.assertIn(reason, self.log.getvalue())

    def expect_advice(self):
        row, = stages(self.sim, self.frame, mapper)
        self.assertEqual((row["type"], row["stage"]), ("advice", "final"))
        self.assertEqual(row["forecast"]["win"], .72)

    def test_missing_partial_slow_then_restored_in_the_same_battle(self):
        del self.frame["simulation"]["death_phases"]
        self.expect_block("arms")
        self.frame["simulation"]["death_phases"] = self.links
        self.links["boss_arms_phase1"] = "boss_arms_phase2"
        for _ in range(3):
            self.expect_block("arms")
        self.links["boss_arms_phase2"] = "boss_arms_phase3"
        self.frame["turn_key"] = "test:battle:2"
        self.expect_advice()
        self.links.clear()
        self.expect_block("arms")

    def test_local_edges_take_precedence_and_a_later_phase_needs_no_predecessor(self):
        self.actor["type_ids"] = ["boss_arms_phase1", "boss_arms_phase2"]
        self.links["boss_arms_phase2"] = "boss_arms_phase1"
        self.expect_block("arms")
        self.sim.local["boss_arms_phase2"] = "boss_arms_phase3"
        self.expect_advice()
        self.assertEqual(checked_frame(self.sim, self.frame)[0]["simulation"]["death_phases"], {})

    def test_ordinary_and_terminal_enemies_do_not_wait_for_other_families(self):
        self.links["unrelated"] = "invalid"
        for name in ("other", "boss_brain_lock_health", "boss_lungs_core", "boss_lungs_back_corpse",
                     "boss_eyes", "boss_eyes_stalk_s_corpse", "boss_arms_phase3"):
            self.actor["type_ids"] = [name]
            self.expect_advice()

    def test_only_present_lungs_and_remaining_stalk_stages_are_checked(self):
        self.actor["type_ids"] = ["boss_lungs_back"]
        self.expect_block("lungs")
        self.links["boss_lungs_back"] = "boss_lungs_back_corpse"
        self.expect_advice()
        self.actor["type_ids"] = ["boss_eyes_stalk_m"]
        self.links["boss_eyes_stalk_m"] = "boss_eyes_stalk_s"
        self.expect_block("eyes")
        self.links["boss_eyes_stalk_s"] = "boss_eyes_stalk_s_corpse"
        self.expect_advice()

    def test_later_summons_are_checked_for_the_current_party(self):
        self.actor["type_ids"] = ["boss_body_phase2"]
        with patch("phase_guard.phantom_classes", return_value={
                "synthetic": {"boss_body_failure_demo"}, "unused": {"boss_body_failure_other"}}):
            self.expect_block("body")
            self.assertIn("cherub", self.log.getvalue())
            self.assertIn("phantom", self.log.getvalue())
            self.links["boss_body_phase2"] = "boss_body_phase3"
            self.expect_block("cherub")
            self.links["boss_body_cherub"] = "boss_body_spacer"
            self.expect_block("phantom")
            self.links["boss_body_failure_demo"] = "boss_body_spacer"
            self.expect_advice()
            self.frame["teams"][0]["actors"][0]["type_ids"] = ["unresolved"]
            self.expect_block("phantom")
