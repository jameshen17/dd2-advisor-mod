"""Check both packaging lists, including imports only reached in chapter battles."""
import ast
import hashlib
import json
import os
import re
from pathlib import Path
import unittest
from unittest.mock import patch


ROOT = Path(__file__).resolve().parents[2]
RUNTIME = ROOT / "packaging/runtime"


def module_names(source):
    package = source.removesuffix("/__init__.py").removeprefix("python/").replace("/", ".")
    if source.endswith(".py") and not source.endswith("/__init__.py"):
        package = package.rsplit(".", 2)[0]
    for node in ast.walk(ast.parse((ROOT / source).read_text(encoding="utf-8-sig"))):
        if isinstance(node, ast.Import):
            yield from (entry.name for entry in node.names)
        if isinstance(node, ast.ImportFrom):
            base = node.module or ""
            if node.level:
                base = ".".join(filter(None, (package, base)))
            yield base
            for entry in node.names:
                yield f"{base}.{entry.name}"


def reachable_sources():
    """Walk ordinary and deferred imports from the executable service."""
    found = {"python/dd2trainer/data/live_weights.json"}
    todo = ["advisor-service/broker.py"]
    while todo:
        source = todo.pop()
        if source in found:
            continue
        found.add(source)
        for name in module_names(source):
            if name == "dd2trainer":
                todo.append("python/dd2trainer/__init__.py")
            elif name.startswith("dd2trainer."):
                todo.append("python/dd2trainer/__init__.py")
                if name != "dd2trainer._sim" and name.count(".") == 1:
                    path = "python/" + name.replace(".", "/") + ".py"
                    if name not in {"dd2trainer.GameDb", "dd2trainer.Battle", "dd2trainer.load_db",
                                    "dd2trainer.NUM_FEATURES"}:
                        if not (ROOT / path).is_file():
                            raise AssertionError(f"{source} imports missing {name}")
                        todo.append(path)
            elif "." not in name and not source.startswith("python/"):
                for folder in ("advisor-service", "native-combat-action", "windows-mcp"):
                    path = f"{folder}/{name}.py"
                    if (ROOT / path).is_file():
                        todo.append(path)
                        break
    return found


class RuntimeSources(unittest.TestCase):
    def test_public_action_sources_match_player_target(self):
        archive = json.loads((ROOT / "tools/public/source-allowlist.json").read_bytes())["files"]
        sources = (ROOT / "native-combat-action/combat-sources.txt").read_text().splitlines()
        self.assertCountEqual(["native-combat-action/" + name for name in sources],
                              [name for name in archive if name.startswith("native-combat-action/")
                               and name.endswith(".cs")])
        self.assertIn("CombatOnly.cs", sources)
        self.assertIn("windows-mcp/advisor_read_channel.py", archive)
        self.assertFalse(any(name.endswith(".Internal.cs") for name in archive))

    def test_release_version_matches_reviewed_components_and_package(self):
        import broker
        from probe_pipe import PROBE_VERSION

        self.assertEqual(broker.SERVICE_VERSION, PROBE_VERSION)
        approved = (ROOT / "combat-probe/compatibility/approved.txt").read_text(encoding="utf8")
        versions = [line.split("|")[1:] for line in approved.splitlines() if line.startswith("plugin|")]
        self.assertCountEqual(versions, [[name, PROBE_VERSION] for name in ("probe", "advisor", "native")])
        package = (ROOT / "advisor-mod/package.ps1").read_text(encoding="utf-8-sig")
        self.assertIn("$Version = & (Join-Path $PSScriptRoot '../combat-probe/generate-probe-version.ps1')", package)
        self.assertIn("'--version', $Version", package)
        self.assertIn("combat-probe/build-suite.ps1", package)

    def test_worker_classifies_all_strategy_environment_keys(self):
        from worker import PLAYER_SWITCHES, reset_policy_environment

        # Scan literals so aliases, getenv, subscripts and helpers such as _on all count.
        # Keep paths, experiment controls and tuning values out of the player allowlist.
        internal = {"DD2_" + key for key in """
            AE_CONFIRM_N ATTRITION_GUARDIANS ATTRITION_OTHER_CHAPTERS BOSS BOSS_FOCUS_FIX B_DUTY
            B_RETRACT B_STRESS B_STRESS_MID B_STRESS_SRC DATA_DIR DOMINANCE DOM_GAIN_CLEAN
            DOM_GAIN_DEATHS DOOR_TIE DUTY_CLEAN_TIE DUTY_DEATH_TIE FINISH_DMG_FRAC FINISH_HEAL
            FINISH_LOW_W FINISH_RECOVERY FINISH_STRESS_W GENERAL_SPLASH GUARDIAN HARVEST_KEEP_MEAT
            HARVEST_POS HOLD_BAND HOLD_GATE_HP HOLD_GATE_STRESS HOLD_HP HOLD_HP_W HOLD_LINE
            HOLD_MAX_CANDS HOLD_STRESS HOLD_STRESS_W LEVI_HAND_FOCUS LOC_DIR LUNGS_CLEAR_FIRST
            LUNGS_POSITION LUNGS_SCRIPT LUNGS_SPLIT LUNGS_V2 OVERSTRESS_LINE RECOVER_ROUNDS
            RECOVER_STRESS_DIV REFINE REINFORCEMENT_FINISH REL_CURSE RESCUE_SAMPLES ROLE_DUTY
            ROLLOUT_THREADS RULES_OFF RULE_EXTRA RULE_W STATE_BAND STRESS_CARE STRESS_DANGER
            STRESS_FIRST STRESS_FIRST_AT STRESS_FIRST_CLEAN STRESS_FIRST_DEATHS STRESS_HIGH STYLE
            TRAINER_RUNS V8_CLOSE V8_DANGER V8_REFINE V8_REFINE_DANGER V8_REFINE_EASY V8_SCREEN
        """.split()}
        keys = set()
        for path in (RUNTIME / "sources.txt").read_text(encoding="utf8").splitlines():
            if path.startswith(("#", "advisor-service/", "windows-mcp/")) or not path.endswith(".py"):
                continue
            tree = ast.parse((ROOT / path).read_text(encoding="utf-8-sig"), filename=path)
            keys.update(node.value for node in ast.walk(tree) if isinstance(node, ast.Constant)
                        and isinstance(node.value, str) and re.fullmatch(r"DD2_[A-Z0-9_]+", node.value))
        self.assertFalse(PLAYER_SWITCHES & internal)
        self.assertEqual(keys - internal, set(PLAYER_SWITCHES))
        with patch.dict(os.environ, dict.fromkeys(keys, "1"), clear=True):
            reset_policy_environment()
            self.assertEqual(dict(os.environ), {**dict.fromkeys(PLAYER_SWITCHES, "1"), "DD2_ROLLOUT_RACE": "0"})

    def test_required_files_are_copied_to_the_strategy_directory(self):
        import sys
        from tempfile import TemporaryDirectory

        with patch.object(sys, "path", [str(RUNTIME), *sys.path]):
            from build import copy_source
            from strategy_contract import REQUIRED, EXTENSION
        with TemporaryDirectory() as tmp:
            stage = Path(tmp)
            copy_source(stage)
            strategy = stage / "strategy"
            # build() adds the verified platform extension after copying sources.
            copied = {p.relative_to(strategy).as_posix() for p in strategy.rglob("*") if p.is_file()}
            self.assertLessEqual(REQUIRED - {EXTENSION}, copied)

    def test_all_switches_logged(self):
        from worker import log_policy_settings, PLAYER_SWITCHES
        with patch.dict(os.environ, {"DD2_COWARDICE_FINALS": "0", "DD2_AMBITION_FINALS": "0"},
                        clear=True), patch("builtins.print") as log:
            log_policy_settings()
        output = [c.args[0] for c in log.call_args_list]
        self.assertEqual(len(PLAYER_SWITCHES), 8)
        self.assertEqual({line.split()[1].rstrip(":") for line in output if line.startswith("Advisor ")},
                         PLAYER_SWITCHES)
        self.assertIn("Advisor DD2_AMBITION_TEMPO: inactive (DD2_AMBITION_FINALS disabled)", output)
        self.assertIn("Advisor DD2_COWARDICE_CYCLE: inactive (DD2_COWARDICE_FINALS disabled)", output)

    def test_strategy_dependencies_are_in_both_manifests(self):
        sources = (RUNTIME / "sources.txt").read_text(encoding="utf8").splitlines()
        shipped = {s for s in sources if s and not s.startswith("#")}
        public = set(json.loads((ROOT / "tools/public/source-allowlist.json").read_bytes())["files"])
        self.assertFalse(shipped - public, sorted(shipped - public))
        import sys
        with patch.object(sys, "path", [str(RUNTIME), *sys.path]):
            from strategy_contract import REQUIRED, EXTENSION
        strategy = {name for name in shipped if not name.startswith(("advisor-service/", "windows-mcp/"))}
        self.assertLessEqual(REQUIRED, strategy | {EXTENSION})
        self.assertEqual(shipped, reachable_sources())
        self.assertEqual({s for s in public if s.startswith("python/dd2trainer/")},
                         {s for s in shipped if s.startswith("python/dd2trainer/")})
        weight = ROOT / "python/dd2trainer/data/live_weights.json"
        self.assertEqual(hashlib.sha256(weight.read_bytes()).hexdigest(),
                         json.loads((RUNTIME / "inputs.json").read_bytes())["weightsSha256"])
