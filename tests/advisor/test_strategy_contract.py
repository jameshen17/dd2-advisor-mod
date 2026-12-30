
from hashlib import sha256
import json
from pathlib import Path
import sys
from types import SimpleNamespace
from tempfile import TemporaryDirectory
import unittest
from unittest.mock import Mock, patch

sys.path.insert(0, str(Path(__file__).resolve().parents[2] / "packaging/runtime"))
from strategy_contract import (CHECKSUM, EXTENSION, MANIFEST, REQUIRED, WEIGHTS, StrategyError,
                               active_strategy, check_strategy, manifest_bytes, publish_strategy)


class StrategyContractTest(unittest.TestCase):
    def write_strategy(self, directory, names=REQUIRED, version="1.0.0"):
        for name in names:
            path = directory / name
            path.parent.mkdir(parents=True, exist_ok=True)
            path.write_bytes(name.encode("ascii"))
        encoded = manifest_bytes(directory, version)
        (directory / MANIFEST).write_bytes(encoded)
        digest = sha256(encoded).hexdigest()
        (directory / CHECKSUM).write_text(digest, encoding="ascii")
        return dict(version=version, sha256=digest)

    def test_package_rejects_symbols_private_paths_and_replay(self):
        import struct
        from build import verify_simulator
        with TemporaryDirectory() as directory:
            binary = Path(directory) / "demo.pyd"
            image = bytearray(512)
            image[:2] = b"MZ"
            struct.pack_into("<I", image, 60, 80)
            image[80:86] = b"PE\0\0\x64\x86"
            struct.pack_into("<H", image, 100, 240)
            struct.pack_into("<H", image, 104, 0x20B)
            struct.pack_into("<I", image, 212, 16)
            binary.write_bytes(image)
            verify_simulator(binary)
            for marker in (b"element_start,fixture", b"example.Group.csv", b"RSDS", b"trace.pdb", b"lib/dd2-sim/src/foo.rs", b"replay_" + b"archived_transition",
                           ("Z:" + chr(92) + "sample" + chr(92) + "module").encode("utf-16le")):
                binary.write_bytes(image + marker)
                with self.assertRaises(ValueError):
                    verify_simulator(binary)
            for offset in (92, 264):
                changed = image.copy()
                changed[offset] = 1
                binary.write_bytes(changed)
                with self.assertRaises(ValueError):
                    verify_simulator(binary)

    def test_required_entrypoints_and_version(self):
        with TemporaryDirectory() as temp:
            root = Path(temp)
            self.write_strategy(root, {EXTENSION, WEIGHTS})
            with self.assertRaisesRegex(StrategyError, "入口"):
                check_strategy(root)
            for invalid in ("1.0.0-..", "01.0.0", "1.0.0-.bad"):
                with self.subTest(invalid=invalid), self.assertRaises(ValueError):
                    manifest_bytes(root, invalid)

    def test_rebuilt_manifest_cannot_override_receipt_and_old_version_can_be_selected(self):
        with TemporaryDirectory() as temp:
            root = Path(temp).resolve()
            source = root / "source"
            first = self.write_strategy(source)
            installed = publish_strategy(root, source, first)
            self.assertEqual(active_strategy(root), (installed, first))
            second = self.write_strategy(source, version="1.1.0")
            with self.assertRaisesRegex(StrategyError, "版本|摘要"):
                publish_strategy(root, source, first)
            self.assertEqual(active_strategy(root), (installed, first))
            newer = publish_strategy(root, source, second)
            self.assertEqual(active_strategy(root), (newer, second))
            publish_strategy(root, installed, first)
            self.assertEqual(active_strategy(root), (installed, first))

    def test_patch_without_shared_final_scoring_is_rejected(self):
        with TemporaryDirectory() as temp:
            root = Path(temp).resolve()
            source = root / "candidate"
            receipt = self.write_strategy(source, REQUIRED - {"python/dd2trainer/finals_scoring.py"})
            with self.assertRaisesRegex(StrategyError, "入口"):
                publish_strategy(root, source, receipt)
            self.assertFalse((root / "strategy-receipt.json").exists())

    def test_interface_mismatch_with_valid_receipt(self):
        with TemporaryDirectory() as temp:
            root = Path(temp).resolve()
            receipt = self.write_strategy(root)
            data = json.loads((root / MANIFEST).read_bytes())
            data["requires"]["orderedRollout"] = 1
            encoded = json.dumps(data).encode("ascii")
            receipt["sha256"] = sha256(encoded).hexdigest()
            (root / MANIFEST).write_bytes(encoded)
            (root / CHECKSUM).write_text(receipt["sha256"], encoding="ascii")
            with self.assertRaisesRegex(StrategyError, "orderedRollout.*2"):
                check_strategy(root, receipt)

    def test_bound_runtime_checks_actual_extension_path_hash_and_abi(self):
        sys.path.insert(0, str(Path(__file__).resolve().parents[2] / "advisor-service"))
        from decision_entry import load

        class NeedReview(ValueError):
            pass

        with TemporaryDirectory() as temp:
            root = Path(temp).resolve()
            rules = root / "rules"
            rules.mkdir()
            manifest = dict(files={EXTENSION: "verified"}, requires={"orderedRollout": 2, "combatRules": 3})
            sim = Mock(extension_sha256="verified")
            policy = SimpleNamespace(COMBAT_RULES_REVISION=3, Simulator=Mock(return_value=sim), map_actions=None, NeedReview=NeedReview)
            extension = SimpleNamespace(__file__=str(root / EXTENSION), ORDERED_ROLLOUT_ABI=2, COMBAT_RULES_REVISION=3, hold_stress=lambda: 5)
            trainer = SimpleNamespace(_sim=extension, tactics=SimpleNamespace(HOLD_STRESS=5))
            with patch("strategy_contract.check_strategy", return_value=manifest), patch.dict(
                    sys.modules, {"simulator_policy": policy, "dd2trainer": trainer}), patch.dict(
                    "os.environ"), patch.object(sys, "path", sys.path.copy()):
                self.assertIs(load(root, rules, strategy_receipt={})[0], sim)
                for obj, attr, value in ((extension, "__file__", str(root / "foreign.pyd")),
                                         (sim, "extension_sha256", "changed"),
                                         (policy, "COMBAT_RULES_REVISION", 2),
                                         (extension, "COMBAT_RULES_REVISION", 2),
                                         (extension, "COMBAT_RULES_REVISION", None),
                                         (extension, "ORDERED_ROLLOUT_ABI", 1)):
                    with self.subTest(attr=attr), patch.object(obj, attr, value):
                        with self.assertRaisesRegex(NeedReview, "模拟器"):
                            load(root, rules, strategy_receipt={})
