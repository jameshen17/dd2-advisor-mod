from pathlib import Path
import sys
import os
from types import SimpleNamespace
import tempfile
import unittest
from unittest.mock import patch

sys.path.insert(0, str(Path(__file__).resolve().parents[2] / "advisor-service"))
from broker import identity, publish, read_context, service_status
from protocol import decode, encode


class BrokerTest(unittest.TestCase):
    def test_argument_error_is_not_a_strategy_error(self):
        import subprocess
        run = subprocess.run([sys.executable, str(Path(__file__).parents[2] / "advisor-service/broker.py"),
                              "--portable"], capture_output=True)
        self.assertEqual(run.returncode, 3)

    def test_bad_advice_is_blocked_for_one_turn(self):
        with tempfile.TemporaryDirectory() as tmp:
            folder = Path(tmp)
            row = dict(v=1, session="test", epoch=1, key="turn", ping=1)
            invalid = dict(type="advice", job=4, rev=2, stage="final", actor=1, target=2,
                           skill="test", reason="policy", explanation="x" * 257)
            publish(folder, row, invalid)
            blocked = decode((folder / "advice.json").read_bytes())
            self.assertEqual((blocked["type"], blocked["reason"], blocked["job"]), ("blocked", "incomplete_state", 4))

    def test_redirected_exchange_rejected_before_first_write(self):
        from broker import serve
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            with patch.object(Path, "resolve", return_value=root / "redirected"):
                with self.assertRaisesRegex(OSError, "redirected"):
                    serve(root, root, root / "observation.json", root, alive=lambda: False)
            self.assertEqual(list(root.iterdir()), [])

    def test_launcher_clears_inherited_policy_overrides(self):
        from worker import reset_policy_environment
        with patch.dict(os.environ, {"DD2_TACTICS": "0", "DD2_ROLLOUT_RACE": "1",
                                    "DD2_HOLD_STRESS": "7", "DD2_DATA_DIR": "unapproved", "DD2_FINALS": "0",
                                    "DD2_AMBITION_FINALS": "0", "DD2_COWARDICE_FINALS": "0", "DD2_RESCUE_SAMPLES": "1",
                                    "DD2_LAIR_TRIAGE": "0", "DD2_ATTRITION_RANK": "0", "DD2_ATTRITION_OTHER_CHAPTERS": "1",
                                    "DD2_ATTRITION_GUARDIANS": "1", "UNRELATED_FIXTURE": "preserve"}, clear=True):
            reset_policy_environment()
            self.assertEqual(dict(os.environ), {"DD2_ROLLOUT_RACE": "0", "DD2_FINALS": "0", "DD2_AMBITION_FINALS": "0",
                                                "DD2_COWARDICE_FINALS": "0",
                                                "DD2_LAIR_TRIAGE": "0", "DD2_ATTRITION_RANK": "0", "UNRELATED_FIXTURE": "preserve"})

    def test_eight_switches_survive_two_resets(self):
        from worker import reset_policy_environment
        switches = {"DD2_FINALS": "0", "DD2_AMBITION_FINALS": "1", "DD2_COWARDICE_FINALS": "0",
                    "DD2_ATTRITION_RANK": "1", "DD2_AMBITION_TEMPO": "0", "DD2_COWARDICE_CYCLE": "1",
                    "DD2_LAIR_TRIAGE": "0", "DD2_DENIAL_FOCUS": "1"}
        with patch.dict(os.environ, switches, clear=True):
            for _ in range(2):
                os.environ["DD2_FIELD_TRIAGE"] = "1"
                reset_policy_environment()
                self.assertEqual(dict(os.environ), dict(switches, DD2_ROLLOUT_RACE="0"))

    def test_chapter_switches_survive_worker_start_and_restart(self):
        from worker import reset_policy_environment

        for name in ("DD2_DENIAL_FOCUS", "DD2_AMBITION_TEMPO", "DD2_COWARDICE_CYCLE"):
            for value in ("0", "1", "true"):
                with self.subTest(name=name, value=value), patch.dict(os.environ, {name: value}, clear=True):
                    reset_policy_environment()
                    reset_policy_environment()
                    self.assertEqual(os.environ.get(name), value)

    def test_ordered_worker_count_requires_the_verified_abi(self):
        from worker import configure_ordered_rollouts
        with tempfile.TemporaryDirectory() as tmp, patch("worker.os.cpu_count", return_value=12):
            manifest = Path(tmp) / "manifest.json"
            extension = SimpleNamespace(ORDERED_ROLLOUT_ABI=2)
            self.assertEqual(configure_ordered_rollouts(extension, "expected", manifest), 1)
            manifest.write_text('{"files":{"runtime/_sim.pyd":"expected"}}', encoding="utf8")
            self.assertEqual(configure_ordered_rollouts(extension, "different", manifest), 1)
            self.assertEqual(configure_ordered_rollouts(SimpleNamespace(), "expected", manifest), 1)
            self.assertEqual(configure_ordered_rollouts(extension, "expected", manifest), 4)
            with patch("worker.os.cpu_count", return_value=2):
                self.assertEqual(configure_ordered_rollouts(extension, "expected", manifest), 2)

    def test_windows_speed_tuning_defaults_and_failure(self):
        from worker import apply_execution_speed_setting
        with patch("worker.os.name", "nt"), patch("worker.disable_execution_throttling") as apply:
            apply_execution_speed_setting(False)
            apply.assert_not_called()
            apply_execution_speed_setting(True)
            apply.assert_called_once_with()
            apply.side_effect = OSError("unsupported")
            with patch("builtins.print") as log:
                apply_execution_speed_setting(True)
            self.assertIn("system default", log.call_args.args[0])

    def test_connection_requires_runtime_and_current_probe(self):
        self.assertEqual(service_status(None, True), "worker_restarting")
        self.assertEqual(service_status(None, False), "connecting")
        self.assertEqual(service_status("invalid", True), "runtime_mismatch")
        self.assertEqual(service_status("ready", False), "connecting")
        self.assertEqual(service_status("ready", True), "connected")
        self.assertEqual(service_status("ready", False), "connecting")
        self.assertEqual(service_status("ready", True), "connected")

    def test_fresh_context_and_atomic_response(self):
        with tempfile.TemporaryDirectory() as tmp:
            folder = Path(tmp)
            row = dict(v=1, type="context", session="test", epoch=1, key="s:b:1", ping=1, selected="")
            path = folder / "context.json"
            path.write_bytes(encode(row))
            self.assertEqual(read_context(folder), row)
            publish(folder, row, {"type": "pending"})
            self.assertEqual(identity(row), ("test", 1, "s:b:1"))
            self.assertEqual(identity(row), identity({**row, "selected": "different_skill"}))
            self.assertEqual(decode((folder / "advice.json").read_bytes())["ping"], 1)
            self.assertFalse((folder / "advice.tmp").exists())
            with patch("broker.time", return_value=path.stat().st_mtime + 2):
                self.assertIsNone(read_context(folder))

    def test_atomic_service_and_advice_under_concurrent_reads(self):
        from concurrent.futures import ThreadPoolExecutor
        from threading import Barrier
        import json
        from probe_pipe import OwnedFile, shared_read

        with tempfile.TemporaryDirectory() as tmp:
            path = Path(tmp) / "service-test.json"
            pulse = OwnedFile(path, atomic_replace=True)
            initial = {"status": "connected", "pulse_ms": 0}
            pulse.publish(json.dumps(initial).encode())
            start = Barrier(2)

            def write():
                start.wait()
                for seq in range(1, 20001):
                    pulse.publish(json.dumps(dict(initial, pulse_ms=seq)).encode())

            def read():
                start.wait()
                previous = -1
                for _ in range(30000):
                    with shared_read(path) as source:
                        row = json.load(source)
                    self.assertEqual(row["status"], "connected")
                    self.assertGreaterEqual(row["pulse_ms"], previous)
                    previous = row["pulse_ms"]

            with ThreadPoolExecutor(max_workers=2) as workers:
                writer = workers.submit(write)
                reader = workers.submit(read)
                reader.result()
                writer.result()
            with shared_read(path) as source:
                self.assertEqual(json.load(source)["pulse_ms"], 20000)
            pulse.clear()

    @unittest.skipUnless(sys.platform == "win32", "Windows mutex")
    def test_single_reader(self):
        from threading import Thread
        from uuid import uuid4
        sys.path.insert(0, str(Path(__file__).resolve().parents[2] / "windows-mcp"))
        from probe_pipe import reader_slot

        result = []
        name = "Local\\DD2AdvisorTest-" + str(uuid4())

        def claim(slot=name):
            with reader_slot(slot) as owned:
                result.append(owned)

        with reader_slot(name) as owned:
            self.assertTrue(owned)
            thread = Thread(target=claim)
            thread.start()
            thread.join()
            self.assertEqual(result, [False])
            thread = Thread(target=claim, args=(name + "-other",))
            thread.start()
            thread.join()
            self.assertEqual(result, [False, True])
        claim()
        self.assertEqual(result, [False, True, True])
