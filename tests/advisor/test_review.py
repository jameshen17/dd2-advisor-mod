from pathlib import Path
import sys
import tempfile
import unittest
from unittest.mock import patch

ROOT = Path(__file__).resolve().parents[2]
sys.path[:0] = [str(ROOT / p) for p in ("advisor-service", "windows-mcp")]
from combat import stages
from observation import project
from probe_pipe import ProbeCache
from reasons import explanation_for
from sample import frame, probe_record
from test_combat import FakeSim, mapper


class ReviewTest(unittest.TestCase):
    def test_01_probe_preexisting_bleed_and_combo_are_not_new(self):
        f = frame()
        enemy = f["teams"][1]["actors"][0]
        enemy["simulation"]["TokenContainer"] = [
            dict(m_Definition="combo", m_DurationAmountRemaining=2, m_SourceActorGuid=11)]
        enemy["simulation"]["DotContainer"] = [
            dict(m_Definition="bleed", m_DurationAmountRemaining=3, m_SourceActorGuid=11)]
        f = project(probe_record(f))
        after = {"22": dict(alive=True, hp=12, tokens={"combo": 1}, dots=[["bleed", 3]])}
        d = FakeSim()
        d.skill_profile = lambda _: '{"lists":{"target":[{"token_add":["combo",1],"dot_add":["bleed"]}]}}'
        code, _ = explanation_for(d, f, f["legal_actions"][0], 22, {"immediate": [after]}, None, None)
        self.assertEqual(f["teams"][1]["actors"][0]["tokens"], ["combo"])
        self.assertEqual(f["teams"][1]["actors"][0]["dots"][0]["source"], 11)
        self.assertNotIn(code, ("dot", "control"))

    def test_02_swap_names_the_retreating_ally(self):
        f = frame()
        hero = f["teams"][0]["actors"][0]
        hero.update(rank=3)
        f["teams"][0]["actors"].append(dict(hero, id=33, rank=2, hp=2))
        row = dict(action="test_move", skill="test_move", forced=False)
        class Names:
            def actor(self, unit):
                return {11: "医生", 33: "小丑", 22: "敌人"}[unit["id"]]
        code, why = explanation_for(FakeSim(), f, row, 33, {
            "rules": [("boss_harvest_pos", 1, "退出")],
            "immediate": [{"11": {"rank": 2}, "33": {"rank": 3}}],
        }, None, Names())
        self.assertEqual(code, "mechanism")
        self.assertIn("小丑退到 3 号位，躲开活吞", why)

    def test_04_source_loss_publishes_revocation(self):
        from broker import lost_source
        context = dict(session="test", epoch=1, key="turn", selected="")
        self.assertTrue(lost_source(("test", 1, "turn"), context, None))
        self.assertFalse(lost_source(("test", 1, "turn"), dict(context, epoch=2), None))

    def test_05_game_exit_stops_without_battle_context(self):
        from broker import serve
        with tempfile.TemporaryDirectory() as tmp, patch("broker.sleep") as sleep:
            root = Path(tmp)
            serve(root, root, root / "observation.json", root, alive=lambda: False)
            sleep.assert_not_called()
            self.assertEqual(list(root.iterdir()), [])

    def test_04_and_05_live_exchange_revokes_then_joins_worker(self):
        from broker import publish, serve
        context = dict(v=1, type="context", session="test", epoch=1, key="turn", ping=1, selected="")
        with tempfile.TemporaryDirectory() as tmp, patch("broker.read_context", return_value=context), \
             patch("observation.ObservationFile.read", side_effect=[{"turn_key": "turn"}, None]), \
             patch("multiprocessing.Pipe"), patch("multiprocessing.Process") as process, \
             patch("broker.publish", wraps=publish) as sent, patch("broker.sleep"):
            pipe = sys.modules["multiprocessing"].Pipe
            from unittest.mock import Mock
            parent, child = Mock(), Mock()
            parent.poll.return_value = False
            pipe.return_value = parent, child
            root = Path(tmp)
            alive = iter((True, True, False))
            serve(root, root, root / "observation.json", root, alive=lambda: next(alive))
            self.assertEqual([args.args[2]["type"] for args in sent.call_args_list], ["pending", "revoke"])
            process.return_value.terminate.assert_called_once()
            process.return_value.join.assert_called_once()
            self.assertEqual(list(root.iterdir()), [])

    @unittest.skipUnless(sys.platform == "win32", "Windows process handle")
    def test_05_process_handle_detects_exit(self):
        import subprocess
        from broker import attach_game
        child = subprocess.Popen([sys.executable, "-B", "-c", "import time; time.sleep(20)"],
                                 creationflags=subprocess.CREATE_NO_WINDOW)
        alive, close = attach_game(child.pid)
        try:
            self.assertTrue(alive())
            child.terminate()
            child.wait(timeout=3)
            self.assertFalse(alive())
        finally:
            close()
            if child.poll() is None:
                child.terminate()
                child.wait(timeout=3)

    def test_06_mirror_refuses_unowned_files(self):
        with tempfile.TemporaryDirectory() as tmp:
            cache = ProbeCache()
            wrong = Path(tmp) / "observation.json"
            cache.mirror = str(wrong)
            cache.latest = {"state": 1}
            cache.publish_mirror()
            self.assertFalse(wrong.exists())
            path = Path(tmp) / "DD2Advisor/live/1234/observation.json"
            path.parent.mkdir(parents=True)
            path.write_bytes(b"not ours")
            pending = path.with_suffix(".json.tmp")
            pending.write_bytes(b"also not ours")
            cache.mirror = str(path)
            cache.latest = None
            cache.publish_mirror()
            cache.latest = {"state": 1}
            cache.publish_mirror()
            self.assertEqual(path.read_bytes(), b"not ours")
            self.assertEqual(pending.read_bytes(), b"also not ours")
            packet = cache.mirror_file.path
            self.assertNotEqual(packet.read_bytes(), b"not ours")
            packet.unlink()
            packet.write_bytes(b"new independent owner")
            cache.close_mirror()
            self.assertEqual(packet.read_bytes(), b"new independent owner")

    def test_07_boss_only_publishes_final_choice(self):
        f = frame()
        sim = FakeSim()
        prepare = sim.prepare
        sim.prepare = lambda f: (*prepare(f)[:5], 1, {"items": []})
        next_plan = stages(sim, f, mapper)
        first = next(next_plan)
        self.assertEqual((first.get("stage"), first.get("target")), ("final", 22))
        self.assertIn("forecast", first)

    def test_08_four_samples_are_counts_and_metrics_are_not_reasons(self):
        f = frame()
        row = f["legal_actions"][0]
        samples = [{"22": {"alive": alive}} for alive in (False, False, False, True)]
        code, why = explanation_for(FakeSim(), f, row, 22, {"immediate": samples}, None, None)
        self.assertEqual(code, "finish")
        self.assertIn("75% 几率击杀", why)
        f["teams"][1]["actors"][0]["type_ids"] = ["enemy_corpse"]
        code, _ = explanation_for(FakeSim(), f, row, 22, {"immediate": samples}, None, None)
        self.assertNotEqual(code, "finish")
        code, _ = explanation_for(FakeSim(), f, row, 22, {}, {"win": 1, "clean": .95}, None)
        self.assertEqual(code, "unclear")
