"""Verify what the recorder can confirm from an observed selection."""
from copy import deepcopy
import json
import os
from threading import Event
import tempfile
from unittest.mock import patch
from zipfile import ZipFile
from pathlib import Path, PureWindowsPath
import unittest

from issue_export import prepare_export
from journal import Battle, Journal, summarize_terminal
from record import Record, battle_path, delete_recordings, read_battle
from sample import frame
from synthetic_fixtures import journal_receipts


class JournalTest(unittest.TestCase):
    def test_confirmation_needs_matching_selection_and_following_state(self):
        before = frame()
        battle = Battle(before)
        battle.observe(before)
        battle.selections[1] = dict(actor=11, skill="strike", target=22, turn_seq=1)
        self.assertEqual(battle.result(None)[0]["confirmation"], "unconfirmed")
        after = frame()
        after["turn_key"] = "test:battle:5"
        after["advisor_snapshot"] = {"last_action": dict(battle.selections[1])}
        battle.observe(after)
        matched = battle.result(None)[0]
        self.assertEqual(matched["confirmation"], "confirmed")
        self.assertEqual(matched["after"]["active_actor"], 11)
        battle.selections[1]["target"] = 23
        self.assertEqual(battle.result(None)[0]["confirmation"], "unconfirmed")

    def test_midround_and_sequence_gap_are_incomplete(self):
        before = frame()
        before["round"] = 2
        self.assertTrue(Battle(before).incomplete)
        before["round"] = 1
        battle = Battle(before)
        battle.observe(before)
        self.assertFalse(battle.incomplete)
        after = frame()
        after["turn_key"] = "test:battle:3"
        battle.observe(after)
        self.assertTrue(battle.incomplete)

    def test_synthetic_replay_records_six_native_receipts_and_the_manual_choice(self):
        self.check_receipts(journal_receipts(), "player_strike", "advisor_strike")

    def check_receipts(self, sample, manual_skill, proposed_skill):
        first = frame()
        battle = Battle(first)
        for row in sample["turns"]:
            receipt = row["receipt"]
            before = dict(first, turn_key=f"trial:battle:{row['turn']}", active_actor=receipt["actor"],
                          round=row["round"], turn_index=row["turn_index"], legal_actions=[row["legal"]])
            battle.observe(before)
            battle.turns[row["turn"]] = row["advice"]
            self.assertIsNone(row["legacy_action"])
            self.assertEqual(row["legacy_confirmation"], "unconfirmed")
            battle.record_action(receipt)
            if receipt["type"] == "action_execution":
                # A matching native selection and repeat poll of the last receipt are one action.
                battle.record_action({**receipt, "type": "observed_selection"})
                battle.record_action(receipt)
        terminal = summarize_terminal({"reason": "result", "fight_complete": True})
        self.assertEqual(sample["terminal_legacy"], {"reason": "exit", "outcome": "unconfirmed"})
        self.assertEqual(terminal["outcome"], "won")
        records = battle.result(terminal)
        self.assertEqual(len(records), 7)
        self.assertTrue(all(row["confirmation"] == "confirmed" for row in records))
        self.assertEqual(records[1]["action"]["skill"], manual_skill)
        self.assertEqual(records[1]["advice"]["skill"], proposed_skill)
        self.assertEqual(records[1]["receipt"]["type"], "observed_selection")
        self.assertEqual(records[6]["receipt"]["type"], "action_execution")
        self.assertTrue(records[6]["after"]["fight_complete"])
        battle.record_action({**sample["turns"][0]["receipt"], "target": 999})
        self.assertIsNone(battle.result(terminal)[0]["action"])

    def test_terminal_distinguishes_retreat_loss_and_unverified_exit(self):
        self.assertEqual(summarize_terminal({"retreated": True})["outcome"], "retreated")
        self.assertEqual(summarize_terminal({"reason": "result", "fight_complete": False,
                                             "actors": [{"team": 0, "dead": True}]})["outcome"], "lost")
        self.assertEqual(summarize_terminal({"reason": "exit",
                                             "actors": [{"team": 0, "dead": False}]})["outcome"], "unconfirmed")

    def test_removed_opening_hero_still_counts_at_terminal(self):
        battle = Battle(frame())
        battle.observe(frame())
        terminal = {"reason": "result", "actors": [{"team": -1, "actor": 11, "dead": True}]}
        self.assertEqual(summarize_terminal(terminal, battle.heroes)["outcome"], "lost")
        self.assertEqual(summarize_terminal(terminal, {11, 99})["outcome"], "unconfirmed")
        self.assertEqual(summarize_terminal({**terminal, "retreated": True}, battle.heroes)["outcome"], "retreated")

    def test_recording_preserves_turn_order_results_and_compact_inventory(self):
        battle = Battle(frame())
        for seq in (1, 2, 3):
            observed = frame()
            observed["turn_key"] = f"test:battle:{seq}"
            if seq == 3:
                observed["simulation"]["context"].pop("items")
            observed["teams"][1]["actors"][0]["simulation"]["m_RoundCount"] = seq
            battle.observe(observed)
        enemy = dict(type="skill_result", actor=22, team=1, results=[dict(target=11, hit=False)])
        battle.record_action(enemy)
        changes = battle.context_changes()
        self.assertEqual(changes, {1: {"items": []}, 3: {}})
        self.assertEqual(battle.skill_results, [enemy])
        rows = dict(turns=battle.result(None), combat_context_changes=changes)
        self.assertEqual(rows["turns"][1]["before"]["turn_order"], frame()["turn_order"])
        self.assertEqual(rows["turns"][1]["before"]["teams"][1]["actors"][0]["simulation"]["m_RoundCount"], 2)

    def test_pass_alias_uses_only_the_observed_legal_variant(self):
        before = frame()
        before["turn_key"] = "test:battle:490"
        before["legal_actions"] = [dict(action="pass", skill="pass_heal", forced=False, targets=[11])]
        action = dict(type="observed_selection", actor=11, skill="pass", target=0, turn_seq=490)
        battle = Battle(before)
        battle.observe(before)
        battle.record_action(action)
        battle.record_action(dict(action, type="action_execution", status="executed", skill="pass_heal",
                                  probe_receipt=action))
        row = battle.result(None)[0]
        self.assertEqual(row["confirmation"], "confirmed")
        self.assertEqual(row["action"]["skill"], "pass_heal")
        self.assertEqual(row["receipt"]["type"], "action_execution")
        before["legal_actions"].append(dict(action="pass", skill="pass_stress", forced=False, targets=[11]))
        ambiguous = Battle(before)
        ambiguous.observe(before)
        ambiguous.record_action(action)
        self.assertEqual(ambiguous.result(None)[0]["confirmation"], "unconfirmed")


class EvidenceTest(unittest.TestCase):
    def evidence(self):
        before = frame()
        battle = Battle(before)
        battle.observe(before)
        auto = dict(type="action_execution", status="executed", actor=11, target=22,
                    skill="strike", turn_seq=1)
        battle.record_action(auto)
        battle.record_action(dict(type="skill_result", actor=11, skill="strike", round=1,
                                  turn_index=0, targets=[22], results=[
                                      dict(actor=11, target=22, skill="strike", damage=3)]))
        battle.turns[1] = dict(type="advice", actor=11, target=22, skill="strike",
                               stage="final", strategy_path="test_policy",
                               forecast=dict(samples=20, win=.75),
                               prediction=dict(settlement={"damage": dict(expected=4, stochastic=False)}))
        battle.action_log_complete = True
        return battle

    def test_failed_append_can_retry_without_losing_previous_battles(self):
        from contextlib import contextmanager
        from unittest.mock import Mock
        original = Path.open
        for first in (True, False):
            for short in (True, False):
                with self.subTest(first=first, short=short), tempfile.TemporaryDirectory() as folder:
                    base = Path(folder) / "test.jsonl"
                    journal = Journal(None, base, Event())
                    if not first:
                        journal.write(None, self.evidence(), None)
                    before = b"" if first else journal.path.read_bytes()

                    @contextmanager
                    def broken(path, mode, **kwargs):
                        with original(path, mode, **kwargs) as handle:
                            def write(data):
                                handle.write(data[:5])
                                if short:
                                    return 5
                                raise OSError("interrupted")
                            proxy = Mock(wraps=handle)
                            proxy.write = write
                            yield proxy

                    with patch.object(Path, "open", broken):
                        journal.write(None, self.evidence(), None)
                    self.assertEqual(journal.write_status, "error")
                    self.assertEqual(journal.path.exists(), not first)
                    if not first:
                        self.assertEqual(journal.path.read_bytes(), before)
                    journal.write(None, self.evidence(), None)
                    self.assertEqual(journal.write_status, "active")
                    self.assertEqual(len(journal.path.read_bytes().splitlines()), 1 if first else 2)

    def test_modes_limit_and_shutdown(self):
        with tempfile.TemporaryDirectory() as temp:
            base = Path(temp) / "evidence.jsonl"
            stop = Event()
            off = Journal(None, base, stop, mode="off")
            Record(base, mode="off").close()
            off.observe(frame())
            stop.set()
            off.poll()
            self.assertEqual(list(Path(temp).iterdir()), [])

            battle = self.evidence()
            manual_frame = dict(frame(), turn_key="test:battle:2", turn_index=1)
            battle.observe(manual_frame)
            battle.record_action(dict(type="observed_selection", actor=11, target=22,
                                      skill="strike", turn_seq=2))
            terminal = summarize_terminal({"fight_complete": True})
            summary = Journal(None, base, stop)
            summary.write(None, battle, terminal)
            row = read_battle(battle_path(base), 1)
            self.assertEqual(row["mode"], "summary")
            self.assertEqual(row["control"], "mixed")
            self.assertNotIn("simulation", row["turns"][0]["before"])
            length = battle_path(base).stat().st_size
            summary.max_bytes = length
            summary.write(None, battle, terminal)
            self.assertEqual(summary.write_status, "limit")
            self.assertEqual(battle_path(base).stat().st_size, length)
            delete_recordings(base)
            detail = Journal(None, base, stop, mode="detailed")
            detail.observe(frame())
            detail.poll()
            row = read_battle(battle_path(base), 1)
            self.assertEqual(row["mode"], "detailed")
            self.assertIn("simulation", row["turns"][0]["before"])
            self.assertIsNone(row["terminal"])
            self.assertIn("session_ended", row["gaps"])
            self.assertFalse(row["complete"])

    def test_native_poll_matches_battle_and_exposes_event_gaps(self):
        with tempfile.TemporaryDirectory() as temp:
            base = Path(temp) / "evidence.jsonl"
            journal = Journal(Path(temp), base, Event(), versions={"advisor": "1.2.3"})
            before = dict(frame(), game_version="2.3.4")
            journal.observe(before)
            key = ("test", "battle")
            battle = journal.battles[key]
            matched = dict(battle="battle", type="observed_selection", actor=11,
                           target=22, skill="strike", turn_seq=1)
            wrong = dict(matched, battle="different", target=99)
            packet = dict(status="ok", battle="different", gap=False, next_cursor=3, last_event=3,
                          events=[wrong, matched], terminal={"fight_complete": True},
                          versions={"native_action": "3.4.5", "probe": "4.5.6"})
            with patch("journal.send_request", return_value=packet):
                self.assertIsNone(journal.poll_battle(key, battle))
                self.assertEqual(battle.cursor, 0)
                packet.update(battle="battle", gap=True)
                finished = journal.poll_battle(key, battle)
            journal.write(key, *finished)
            journal.observe(before)
            self.assertNotIn(key, journal.battles)
            report = read_battle(battle_path(base), 1)
            self.assertEqual(report["versions"], {"advisor": "1.2.3", "game": "2.3.4",
                                                   "native_action": "3.4.5", "probe": "4.5.6"})
            self.assertEqual(report["turns"][0]["action"]["target"], 22)
            self.assertEqual(report["turns"][0]["control"], "unknown")
            self.assertIn("native_events", report["gaps"])

    def test_journal_never_appends_to_another_writer_or_player_file(self):
        with tempfile.TemporaryDirectory() as temp:
            base = Path(temp) / "evidence.jsonl"
            owner = Journal(None, base, Event())
            second = Journal(None, base, Event())
            owner.write(None, self.evidence(), None)
            self.assertIsNotNone(owner.identity)
            before = battle_path(base).read_bytes()
            second.write(None, self.evidence(), None)
            self.assertEqual(second.write_status, "error")
            self.assertEqual(battle_path(base).read_bytes(), before)
            battle_path(base).write_bytes(b"player file")
            owner.write(None, self.evidence(), None)
            self.assertEqual(owner.write_status, "error")
            self.assertEqual(battle_path(base).read_bytes(), b"player file")

    def test_storage_failures_are_nonfatal(self):
        with tempfile.TemporaryDirectory() as temp:
            base = Path(temp) / "evidence.jsonl"
            journal = Journal(None, base, Event())
            with patch("pathlib.Path.open", side_effect=OSError(28, "disk full")):
                journal.write(None, self.evidence(), None)
                self.assertEqual(journal.write_status, "error")
                self.assertTrue(Record(base).closed)
            record = Record(base)
            handle = record.handle
            with patch.object(handle, "write", side_effect=OSError(28, "disk full")):
                record.note(1, {"type": "pending"})
            self.assertTrue(record.closed)

    def test_export_preview_and_replay_errors_keep_chinese_text(self):
        from issue_export import IssueExport

        self.assertIn("战斗方式、结局、缺口", IssueExport(b"{}").preview()["battle.json"])
        with tempfile.TemporaryDirectory() as temp:
            path = Path(temp) / "empty.jsonl"
            path.touch()
            with self.assertRaisesRegex(ValueError, "战斗编号须大于零"):
                read_battle(path, 0)
            with self.assertRaisesRegex(ValueError, "战斗不存在"):
                read_battle(path, 1)
            path.write_text("{}\n", encoding="utf-8")
            with self.assertRaisesRegex(ValueError, "未知战报版本"):
                read_battle(path, 1)


    def test_issue_export_accepts_only_bounded_known_metadata(self):
        with tempfile.TemporaryDirectory() as temp:
            source = Path(temp) / "local.battles.jsonl"
            data = dict(recording_version=2, versions={"game": "2.3.12345", "advisor": "0.2.0-rc.1",
                                                       "broker": "0.2.0", "third_party": "untrusted"},
                        turns=[{"advice": {"skill": "test_strike_p2_u", "nativeChapter": "eyes",
                                           "forecast": {"samples": int("7656" + "0" * 13)}},
                                "action": {"skill": "test_invented"}}])
            source.write_text(json.dumps(data) + "\n", encoding="utf-8")
            result = json.loads(prepare_export(source, 1, approved_skills={"test_strike"}).payload)
            self.assertEqual(result["versions"], {"game": "2.3.12345", "advisor": "0.2.0-rc.1"})
            self.assertEqual(result["turns"][0]["chapter"], "eyes")
            self.assertEqual(result["turns"][0]["advised_skill"], "test_strike_p2_u")
            self.assertNotIn("actual_skill", result["turns"][0])
            self.assertEqual(result["turns"][0]["forecast"], {})

    def test_issue_export_uses_redacted_snapshot(self):
        with tempfile.TemporaryDirectory() as temp:
            source = Path(temp) / "local.battles.jsonl"
            destination = Path(temp) / "issue.zip"
            private = ("FakeAlice", "acct_847331", str(PureWindowsPath("C:/", "Users", "FakeAlice")))
            battle = self.evidence()
            battle.turns[1]["forecast"]["account"] = private[1]
            battle.turns[1]["skill"] = private[0]
            battle.frames[1]["simulation"]["context"]["path"] = private[2]
            data = dict(recording_version=2, turns=battle.result(None),
                        versions={"game": private[0]}, terminal={"outcome": private[1]},
                        save=private)
            source.write_text(json.dumps(data) + "\n", encoding="utf-8")
            export = prepare_export(source, 1)
            self.assertEqual(set(export.preview()), {"battle.json"})
            source.unlink()
            export.write(destination)
            with ZipFile(destination) as bundle:
                self.assertEqual(bundle.namelist(), ["battle.json"])
                payload = bundle.read("battle.json")
                for value in private:
                    self.assertNotIn(value.encode(), payload)
                for value in (b"simulation", b"skill", b"save", b"path", b"versions"):
                    self.assertNotIn(value, payload)
                self.assertEqual(json.loads(payload)["turns"][0]["forecast"]["samples"], 20)
