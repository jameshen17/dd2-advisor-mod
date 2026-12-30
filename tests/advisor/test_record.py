import os
from pathlib import Path
import tempfile
import unittest

from record import (MAX_FORECAST_SAMPLES, SUMMARY_MAX_AGE, Record, battle_path, closed_marker,
                    forecast_summary, mark_summary_closed, prune_summaries, recording_identity)
import json


class RecordTest(unittest.TestCase):
    def test_closed_clock_and_partial_delete_preserve_ownership(self):
        from unittest.mock import patch
        from record import delete_recordings
        with tempfile.TemporaryDirectory() as tmp:
            path = Path(tmp) / "events.jsonl"
            writer = Record(path)
            def identity(p):
                value = recording_identity(p)
                if not writer.closed:
                    value[-1] -= 1
                return value
            with patch("record.recording_identity", side_effect=identity):
                writer.close()
            self.assertEqual(writer.identity, recording_identity(path))
            battle_path(path).write_bytes(b"battle")
            expected = [writer.identity, recording_identity(battle_path(path))]
            unlink = Path.unlink
            def busy(p, **kwargs):
                if p == path:
                    raise PermissionError()
                unlink(p, **kwargs)
            with patch.object(Path, "unlink", busy), self.assertRaises(PermissionError):
                delete_recordings(path, expected)
            self.assertFalse(battle_path(path).exists())
            battle_path(path).write_bytes(b"someone else")
            with self.assertRaises(ValueError):
                delete_recordings(path, expected)
            self.assertEqual(battle_path(path).read_bytes(), b"someone else")
            battle_path(path).unlink()
            delete_recordings(path, expected)
            self.assertFalse(path.exists())

    def test_redaction_lifecycle_and_missing_segment(self):
        with tempfile.TemporaryDirectory() as temp:
            path = Path(temp) / "summary.jsonl"
            record = Record(path)
            record.note(1, {"type": "pending"})
            for stage in ("initial", "final"):
                record.note(1, {"type": "advice", "stage": stage, "skill": "test_skill",
                                "reason": "initial", "actor": 556677, "target": 998877,
                                "absolute": "private path"})
            record.note(1, {"type": "revoke"})
            record.close()
            text = path.read_text()
            for private in ("556677", "998877", "private path"):
                self.assertNotIn(private, text)
            rows = [json.loads(line) for line in text.splitlines()]
            self.assertEqual([row["event"] for row in rows], [1, 2, 3, 4])
            self.assertEqual([row.get("stage", row["type"]) for row in rows],
                             ["pending", "initial", "final", "revoke"])

    def test_sample_counts_are_bounded(self):
        self.assertEqual(forecast_summary({"samples": MAX_FORECAST_SAMPLES}), {"samples": MAX_FORECAST_SAMPLES})
        for count in (True, 0, MAX_FORECAST_SAMPLES + 1, int("7656" + "0" * 13)):
            self.assertEqual(forecast_summary({"samples": count}), {})

    def test_unowned_files_never_receive_a_marker(self):
        with tempfile.TemporaryDirectory() as temp:
            root = Path(temp).resolve()
            folder = root / "summary" / "34-56"
            folder.mkdir(parents=True)
            path = folder / ("a" * 32 + ".events.jsonl")
            writer = Record(path)
            writer.close()
            self.assertIsNotNone(writer.identity)
            battle_path(path).write_text("keep")
            mark_summary_closed(root, path, writer.identity, None)
            self.assertFalse(closed_marker(path).exists())
            battle_path(path).unlink()
            path.write_text("replaced")
            mark_summary_closed(root, path, writer.identity, None)
            self.assertFalse(closed_marker(path).exists())

    def test_prunes_only_marked_expired_closed_summaries(self):
        with tempfile.TemporaryDirectory() as temp:
            root = Path(temp).resolve()
            cutoff = SUMMARY_MAX_AGE + 2

            def sample(mode, session, key, *, marked, old):
                folder = root / mode / session
                folder.mkdir(parents=True, exist_ok=True)
                path = folder / (key * 32 + ".events.jsonl")
                path.write_text("{}\n")
                battle_path(path).write_text("{}\n")
                if marked:
                    mark_summary_closed(root, path, recording_identity(path), recording_identity(battle_path(path)))
                if old and closed_marker(path).exists():
                    os.utime(closed_marker(path), (1, 1))
                return path

            expired = sample("summary", "12-34", "a", marked=True, old=True)
            recent = sample("summary", "12-34", "b", marked=True, old=False)
            unmarked = sample("summary", "12-34", "c", marked=False, old=True)
            modified = sample("summary", "12-34", "d", marked=True, old=True)
            current = sample("summary", "21-43", "e", marked=True, old=True)
            detailed = sample("detailed", "12-34", "f", marked=False, old=True)
            modified.write_text("replacement\n")
            player_file = expired.parent / "notes.txt"
            player_file.write_text("keep")
            prune_summaries(root, current, now=cutoff)
            self.assertFalse(expired.exists() or battle_path(expired).exists() or closed_marker(expired).exists())
            for path in (recent, unmarked, modified, current, detailed, player_file):
                self.assertTrue(path.exists(), path)
