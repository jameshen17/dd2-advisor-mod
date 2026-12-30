
import json
import os
from pathlib import Path
import sys
from tempfile import TemporaryDirectory
import unittest
from unittest.mock import patch
from zipfile import ZipFile

sys.path.insert(0, str(Path(__file__).resolve().parents[2] / "advisor-service"))
from evidence_bridge import EvidenceBridge
from record import battle_path


class EvidenceBridgeTest(unittest.TestCase):
    def test_export_skill_allowlist_needs_no_policy_import(self):
        from issue_export import catalogue_skill_ids, redact

        with TemporaryDirectory() as directory, patch.dict(sys.modules, {"dd2trainer": None,
                                                                        "dd2trainer.catalogue": None}):
            root = Path(directory)
            (root / "zh_CN.po").write_text(
                'msgctxt "skill_name_demo"\nmsgid "demo"\nmsgstr "private"\n\n'
                '# msgctxt "skill_name_comment"\nmsgid "ignored"\n'
                'msgctxt "skill_name_truncated"\n', encoding="utf-8-sig")
            skills = catalogue_skill_ids(root)
            self.assertEqual(skills, {"demo", "pass", "pass_heal", "pass_stress", "move_forward", "move_back"})
            turns = [{"advice": {"skill": "demo_u"}, "action": {"skill": "private"}}]
            row, = redact({"turns": turns}, skills)["turns"]
            self.assertEqual(row["advised_skill"], "demo_u")
            self.assertNotIn("actual_skill", row)

    def test_preview_ticket_exports_same_bytes_once_and_delete_stops_writer(self):
        with TemporaryDirectory() as directory:
            root = Path(directory)
            source = root / "record.events.jsonl"
            source.touch()
            battle = battle_path(source)
            end = dict(recording_version=2, mode="summary", terminal=dict(outcome="won"), turns=[])
            battle.write_text(json.dumps(end) + "\n", encoding="ascii")
            stopped = []
            bridge = EvidenceBridge(root, source, root / "logs", root / "fallback", lambda: stopped.append(True))
            preview = bridge.handle({"op": "preview", "battle": "latest"})
            self.assertTrue(preview["ok"])
            self.assertEqual(preview["number"], 1)
            self.assertEqual(set(preview["files"]), {"battle.json"})
            battle.write_text(json.dumps({**end, "terminal": {"outcome": "lost"}}) + "\n", encoding="ascii")
            command = {"op": "write", "ticket": preview["ticket"]}
            self.assertTrue(bridge.handle(command)["ok"])
            with ZipFile(next((root / "logs").glob("*.zip"))) as archive:
                self.assertEqual(archive.namelist(), ["battle.json"])
                self.assertEqual(json.loads(archive.read("battle.json"))["outcome"], "won")
            self.assertEqual(bridge.handle(command), {"ok": False, "error": "ticket"})
            self.assertEqual(bridge.handle({"op": "delete"}), {"ok": True})
            self.assertEqual(stopped, [True])
            self.assertFalse(source.exists() or battle.exists())
            self.assertEqual(bridge.handle({"op": "preview", "battle": "latest"}), {"ok": False, "error": "empty"})

    def test_expired_ticket_and_read_only_destination(self):
        with TemporaryDirectory() as directory:
            path = Path(directory)
            source = path / "record.events.jsonl"
            battle_path(source).write_text('{"recording_version":2,"turns":[]}\n', encoding="ascii")
            bridge = EvidenceBridge(path, source, source, path / "fallback", lambda: None)
            with patch("evidence_bridge.monotonic", return_value=10):
                preview = bridge.handle({"op": "preview", "battle": "latest"})
            with patch("evidence_bridge.monotonic", return_value=500):
                result = bridge.handle({"op": "write", "ticket": preview["ticket"]})
                self.assertEqual(result, {"ok": False, "error": "ticket"})
            preview = bridge.handle({"op": "preview", "battle": "latest"})
            source.touch()  # Can't create the primary export directory at a regular file.
            result = bridge.handle({"op": "write", "ticket": preview["ticket"]})
            self.assertEqual(result, {"ok": True, "location": "user_logs"})

    def test_latest_completed_battle_can_be_previewed_after_restart(self):
        with TemporaryDirectory() as directory:
            root = Path(directory)
            archive = root / "recordings"
            folder = archive / "summary/42-123"
            folder.mkdir(parents=True)
            first = folder / (("a" * 32) + ".events.battles.jsonl")
            last = folder / (("b" * 32) + ".events.battles.jsonl")
            first.write_text('{"recording_version":2,"turns":[]}\n', encoding="ascii")
            last.write_text('{"recording_version":2,"turns":[]}\n' * 2 + '{"incomplete"', encoding="ascii")
            os.utime(first, (1, 1))
            os.utime(last, (2, 2))
            bridge = EvidenceBridge(root, None, root / "logs", root / "fallback", lambda: None,
                                    archive_root=archive)
            answer = bridge.handle({"op": "preview", "battle": "latest"})
            self.assertTrue(answer["ok"])
            self.assertEqual(answer["number"], 2)
            self.assertEqual(bridge.handle({"op": "delete"}), {"ok": True})
            self.assertTrue(first.exists() and last.exists())


    def test_malformed_record_returns_invalid_and_next_preview_works(self):
        with TemporaryDirectory() as directory:
            root = Path(directory)
            record = root / "record.events.jsonl"
            bridge = EvidenceBridge(root, record, root / "out", root / "fallback", lambda: None)
            action = {"op": "preview", "battle": "latest"}
            for bad in ({"turns": [[]]}, {"turns": [{"advice": "bad"}]}, {"terminal": 3}, {"gaps": 3}):
                battle_path(record).write_text(json.dumps({"recording_version": 2, **bad}) + "\n")
                self.assertEqual(bridge.handle(action), {"ok": False, "error": "invalid"})
            battle_path(record).write_text('{"recording_version":2,"turns":[]}\n')
            self.assertTrue(bridge.handle(action)["ok"])

    def test_file_channel_places_only_bounded_session_response(self):
        with TemporaryDirectory() as directory:
            path = Path(directory)
            bridge = EvidenceBridge(path, None, path / "logs", path / "fallback", lambda: None)
            request = path / "advisor-evidence.request.json"
            request.write_text(json.dumps(dict(id="0" * 32, op="preview", battle="latest")), encoding="ascii")
            bridge.poll()
            response = path / ("evidence-" + "0" * 32 + ".result.json")
            self.assertFalse(request.exists())
            self.assertEqual(json.loads(response.read_bytes()), {"ok": False, "error": "empty"})
            bridge.close()
            self.assertFalse(response.exists())
