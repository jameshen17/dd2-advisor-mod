import unittest
from observation import validate
from sample import frame


class ObservationTest(unittest.TestCase):
    def test_legacy_hp_uses_game_rounding(self):
        from combat_frame import current_hp

        for raw, expected in ((14.49, 14), (14.5, 15), (14.51, 15), (-1.5, -1), (-0.5, 0)):
            with self.subTest(raw=raw):
                actor = {"m_Hp": raw, "displayed_hp": 45}
                self.assertEqual(current_hp(actor), expected)
                actor["current_hp"] = expected
                self.assertEqual(current_hp(actor), expected)
        self.assertEqual(current_hp({"current_hp": 13, "m_Hp": 14.5}), 13)
        self.assertIsNone(current_hp({"displayed_hp": 45}))

    def test_cleanup_uses_request_identity_and_age(self):
        from pathlib import Path
        from tempfile import TemporaryDirectory
        from advisor_read_channel import prune_results
        import json, os
        with TemporaryDirectory() as tmp:
            base = Path(tmp)
            for i in range(4):
                stem = str(i) * 32
                path = base / (stem + ".result.json")
                path.write_text(json.dumps({"advisor_request": stem if i < 2 else "other", "status": "ok"})
                                if i < 3 else "private")
                if i != 1:
                    os.utime(path, (1, 1))
            prune_results(base)
            self.assertEqual({p.name[:1] for p in base.iterdir()}, {"1", "2", "3"})

    def test_only_two_matching_reads_can_reach_the_mailbox(self):
        from pathlib import Path
        from tempfile import TemporaryDirectory
        from advisor_read_channel import send_request

        with TemporaryDirectory() as temp:
            folder = Path(temp)
            channels = {"advisor-context.json": "combat_context", "advisor-journal.json": "battle_journal"}
            for filename in [*channels, "other.json"]:
                for operation in [*channels.values(), "submit"]:
                    request = {"operation": operation}
                    if channels.get(filename) == operation:
                        self.assertEqual(send_request(folder, filename, request, 0)["status"], "ack_timeout")
                        (folder / filename).unlink()
                    else:
                        with self.assertRaises(ValueError):
                            send_request(folder, filename, request, 0)
                    self.assertEqual(list(folder.iterdir()), [])

    def test_strict_state(self):
        self.assertIn(("strike", 22), validate(frame()))
        for field in ("TokenContainer", "m_CombatSkills", "m_SkillCooldowns"):
            row = frame()
            del row["teams"][0]["actors"][0]["simulation"][field]
            with self.assertRaises(KeyError):
                validate(row)
        row = frame()
        row["turn_order"][0]["m_TurnType"] = "unknown"
        with self.assertRaises(ValueError):
            validate(row)
        row = frame()
        row["legal_actions"][0]["targets"] = [222]
        with self.assertRaises(ValueError):
            validate(row)

    def test_do_not_conflate_item_action_with_skill(self):
        row = frame()
        row["legal_actions"][0].update(action="item:strike")
        self.assertEqual(validate(row)[("item:strike", 22)]["skill"], "strike")
