import os
from pathlib import Path
import subprocess
import sys
import time
import unittest

ROOT = Path(__file__).resolve().parents[2]


@unittest.skipUnless(sys.platform == "win32", "Windows launcher")
class AutoStartProcessTest(unittest.TestCase):
    def test_game_handle_detects_normal_exit(self):
        from broker import attach_game

        flags = subprocess.CREATE_NO_WINDOW | subprocess.IDLE_PRIORITY_CLASS
        with subprocess.Popen([sys._base_executable, "-c", "input()"], stdin=subprocess.PIPE,
                              creationflags=flags) as game:
            alive, close = attach_game(game.pid)
            try:
                self.assertTrue(alive())
                game.communicate(b"\n", timeout=5)
                self.assertEqual(game.returncode, 0)
                self.assertFalse(alive())
            finally:
                close()

    def test_broker_crash_reaps_only_its_compute_child(self):
        from broker import attach_game

        flags = subprocess.CREATE_NO_WINDOW | subprocess.IDLE_PRIORITY_CLASS
        env = {**os.environ, "PYTHONPATH": os.pathsep.join(
            str(ROOT / p) for p in ("advisor-service", "windows-mcp"))}
        python = sys._base_executable
        with subprocess.Popen([python, "-c", "import time; time.sleep(30)"], creationflags=flags) as sibling:
            try:
                supervisor = """
from broker import own_worker_tree
import subprocess, sys, time
job = own_worker_tree()
child = subprocess.Popen([sys.executable, '-c', 'import time; time.sleep(20)'],
                         creationflags=subprocess.CREATE_NO_WINDOW)
print(child.pid, flush=True)
time.sleep(20)
"""
                with subprocess.Popen([python, "-B", "-c", supervisor], env=env, creationflags=flags,
                                      stdout=subprocess.PIPE) as broker:
                    pid = int(broker.stdout.readline())
                    alive, close = attach_game(pid)
                    try:
                        self.assertTrue(alive())
                        broker.kill()
                        broker.wait(timeout=5)
                        end = time.monotonic() + 5
                        while alive() and time.monotonic() < end:
                            time.sleep(.05)
                        self.assertFalse(alive())
                        self.assertIsNone(sibling.poll())
                    finally:
                        close()
            finally:
                sibling.kill()
