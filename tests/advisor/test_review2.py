import os
import sys
from pathlib import Path
import tempfile
import unittest
from unittest.mock import patch

from combat import stages, descriptor
from observation import validate
from probe_pipe import OwnedFile
from reasons import explanation_for
from sample import frame
from test_combat import FakeSim, command, mapper


class Review2(unittest.TestCase):
    def test_01_failed_cleanup_keeps_mirror_ownership(self):
        with tempfile.TemporaryDirectory() as tmp:
            target = Path(tmp) / "observation.json"
            owned = OwnedFile(target)
            owned.publish(b"old")
            with patch("probe_pipe.os.rename", side_effect=PermissionError("busy")):
                with self.assertRaises(PermissionError):
                    owned.clear()
            owned.publish(b"new")
            self.assertEqual(target.read_bytes(), b"new")
            owned.clear()

    def test_02_same_metadata_edit_survives_clear(self):
        with tempfile.TemporaryDirectory() as tmp:
            target = Path(tmp) / "observation.json"
            owned = OwnedFile(target)
            owned.publish(b"old")
            stat = target.stat()
            target.write_bytes(b"NEW")
            os.utime(target, ns=(stat.st_atime_ns, stat.st_mtime_ns))
            owned.clear()
            self.assertEqual(target.read_bytes(), b"NEW")

    def test_01_restarted_mirror_ignores_leftover_instance(self):
        from probe_pipe import ProbeCache, newest_packet, shared_read
        with tempfile.TemporaryDirectory() as tmp:
            path = Path(tmp) / "DD2Advisor/live/123-456/observation.json"
            path.parent.mkdir(parents=True)
            first = ProbeCache()
            first.mirror = str(path)
            first.latest = {"seq": 1}
            first.publish_mirror()
            old = newest_packet(path, "observation")
            os.utime(old, (1, 1))
            second = ProbeCache()
            second.mirror = str(path)
            second.latest = {"seq": 2}
            second.publish_mirror()
            latest = newest_packet(path, "observation")
            self.assertNotEqual(latest, old)
            with shared_read(latest) as reader:
                second.close_mirror()
                self.assertIn(b'"seq": 2', reader.read())
            self.assertFalse(latest.exists())
            self.assertTrue(old.exists())

    def test_03_first_packet_requires_actual_final_plan(self):
        sim = FakeSim()
        f = frame()
        prepare = sim.prepare
        sim.prepare = lambda row: (*prepare(row)[:5], 1, {"items": []})
        with patch.object(sim, "plan", wraps=sim.plan) as plan:
            first = next(stages(sim, f, mapper))
            self.assertEqual(first["stage"], "final")
            plan.assert_called_once()
            self.assertIs(plan.call_args.args[0], f)

    def test_04_healing_over_time_is_not_damage(self):
        f = frame()
        unit = f["teams"][0]["actors"][0]
        unit["dots"] = [dict(id="heal_hot_small")]
        row = dict(action="strike", skill="strike", forced=False)
        sim = FakeSim()
        sim.skill_profile = lambda _: '{"lists":{"target":[{"heal_amount":4}]}}'
        plan = {"immediate": [{"11": {"alive": True, "hp": 15}}], "before": {"11": {"dot_damage": []}}}
        why = explanation_for(sim, f, row, 11, plan, None, None)[1]
        self.assertNotIn("持续伤害", why)

    def test_04_self_relief_does_not_claim_target_also_benefits(self):
        f = frame()
        actor = f["teams"][0]["actors"][0]
        actor["stress"] = 5
        f["teams"][0]["actors"].append(dict(actor, id=33, stress=2))
        row = dict(action="strike", skill="strike", forced=False)
        sim = FakeSim()
        sim.skill_profile = lambda _: '{"lists":{"to_performer":[{"stress_heal":1}]}}'
        plan = {"immediate": [{"11": {"stress": 4}, "33": {"stress": 2}}]}
        code, why = explanation_for(sim, f, row, 33, plan, None, None)
        self.assertEqual(code, "relief")
        self.assertNotIn("也", why)
        self.assertIn("5→4", why)

    def test_05_formal_pass_is_shown(self):
        f = frame()
        f["legal_actions"] = [dict(action="pass", skill="pass", forced=False, targets=[11])]
        move = dict(command(f, "pass"), target=11)
        result = descriptor(FakeSim(), f, validate(f), move, "final", {"rollouts": {"win": 0., "n": 64}})
        self.assertEqual(result["action"], "pass")
        self.assertEqual(result["stage"], "final")

    def test_03_pending_keeps_one_job_across_fifty_seconds_of_heartbeats(self):
        from unittest.mock import Mock
        from broker import serve
        context = dict(v=1, type="context", session="test", epoch=1, key="turn", ping=1, selected="")
        contexts = [dict(context, ping=ping) for ping in range(1, 4)]
        with tempfile.TemporaryDirectory() as tmp, patch("broker.read_context", side_effect=contexts), \
             patch("observation.ObservationFile.read", return_value={"turn_key": "turn"}), \
             patch("broker.monotonic", side_effect=[0, 13, 51]), patch("broker.sleep"), \
             patch("broker.publish") as publish, patch("multiprocessing.Process") as process, \
             patch("multiprocessing.Pipe") as pipe:
            parent, child = Mock(), Mock()
            parent.poll.return_value = False
            pipe.return_value = parent, child
            root = Path(tmp)
            alive = iter((True, True, True, False))
            def game_alive():
                process.return_value.terminate.assert_not_called()
                return next(alive)
            serve(root, root, root / "observation.json", root, alive=game_alive)
            parent.send.assert_called_once()
            process.assert_called_once()
            replies = [call.args[2] for call in publish.call_args_list]
            self.assertEqual(len(replies), 3)
            self.assertTrue(all(reply["type"] == "pending" for reply in replies))
            self.assertGreater(replies[0]["job"], 0)
            self.assertEqual({reply["job"] for reply in replies}, {replies[0]["job"]})
            # Termination occurs once, when the game exits.
            process.return_value.terminate.assert_called_once()

    def test_formal_memory_is_preserved_for_the_same_battle(self):
        from decision_entry import resolve
        sim, f = FakeSim(), frame()
        memory = {"battle": [1]}
        plan = sim.plan

        def mutate(row, memory, **options):
            memory["battle"].append(2)
            return plan(row, memory={}, **options)

        with patch.object(sim, "plan", side_effect=mutate) as decision:
            for chapter in ("lungs", "arms", "body"):
                f["simulation"]["context"]["ctx"]["boss"] = chapter
                self.assertIsNotNone(resolve(sim, f, validate(f), mapper, confirmed_memory=memory))
                self.assertEqual(decision.call_args.kwargs["chapter"], chapter)
                self.assertIs(decision.call_args.kwargs["memory"], memory)
        self.assertEqual(memory, {"battle": [1, 2, 2, 2]})
