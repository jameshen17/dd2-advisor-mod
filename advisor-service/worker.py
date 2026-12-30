"""Single low-priority simulator process. Results are addressed to the submitted generation."""
import ctypes
import json
from pathlib import Path
import os
import sys


PLAYER_SWITCHES = frozenset({
    "DD2_DENIAL_FOCUS", "DD2_FINALS", "DD2_ATTRITION_RANK", "DD2_LAIR_TRIAGE",
    "DD2_AMBITION_FINALS", "DD2_AMBITION_TEMPO", "DD2_COWARDICE_FINALS", "DD2_COWARDICE_CYCLE",
})


def reset_policy_environment():
    for name in tuple(os.environ):
        if name.upper().startswith("DD2_") and name.upper() not in PLAYER_SWITCHES:
            del os.environ[name]
    os.environ["DD2_ROLLOUT_RACE"] = "0"


def log_policy_settings():
    requires = {"DD2_AMBITION_TEMPO": "DD2_AMBITION_FINALS",
                "DD2_COWARDICE_CYCLE": "DD2_COWARDICE_FINALS"}
    for key in sorted(PLAYER_SWITCHES):
        enabled = os.environ.get(key) != "0"
        state = "enabled" if enabled else "disabled"
        if key in requires and os.environ.get(requires[key]) == "0":
            state = f"inactive ({requires[key]} disabled)"
        print(f"Advisor {key}: {state}", flush=True)
    print("摘要按系统时间保留 30 天。仅清理正常关闭且未修改的摘要，异常退出或旧版的无标记记录需手动清理。", flush=True)


def low_priority():
    if os.name == "nt":
        kernel = ctypes.WinDLL("kernel32", use_last_error=True)
        from ctypes import wintypes
        kernel.GetCurrentProcess.restype = wintypes.HANDLE
        kernel.SetPriorityClass.argtypes = (wintypes.HANDLE, wintypes.DWORD)
        if not kernel.SetPriorityClass(kernel.GetCurrentProcess(), 0x4000):
            raise OSError(ctypes.get_last_error(), "SetPriorityClass")
    else:
        os.nice(10)
    for name in ("DD2_ROLLOUT_THREADS", "RAYON_NUM_THREADS", "OMP_NUM_THREADS", "OPENBLAS_NUM_THREADS"):
        os.environ[name] = "1"


def disable_execution_throttling():
    """Opt this compute process out of Windows execution speed throttling."""
    from ctypes import wintypes

    kernel = ctypes.WinDLL("kernel32", use_last_error=True)
    kernel.GetCurrentProcess.restype = wintypes.HANDLE
    setter = kernel.SetProcessInformation
    setter.argtypes = (wintypes.HANDLE, ctypes.c_int, ctypes.c_void_p, wintypes.DWORD)
    setter.restype = wintypes.BOOL
    state = (wintypes.DWORD * 3)(1, 1, 0)  # Version, EXECUTION_SPEED control, disabled state.
    if not setter(kernel.GetCurrentProcess(), 4, ctypes.byref(state), ctypes.sizeof(state)):
        raise ctypes.WinError(ctypes.get_last_error())


def apply_execution_speed_setting(enabled):
    if not enabled or os.name != "nt":
        print("Advisor execution speed: system default", flush=True)
        return
    try:
        disable_execution_throttling()
    except (AttributeError, OSError) as error:
        print(f"Advisor execution speed: system default ({error})", flush=True)
    else:
        print("Advisor execution speed: throttling disabled", flush=True)


def configure_ordered_rollouts(extension, extension_hash, manifest_path):
    """Require an explicit ABI and a matching release hash before using parallel calls."""
    try:
        expected = json.loads(manifest_path.read_text(encoding="utf-8-sig"))["files"]["runtime/_sim.pyd"]
    except (OSError, ValueError, KeyError, TypeError):
        expected = None
    if (getattr(extension, "ORDERED_ROLLOUT_ABI", None) != 2 or not expected
            or extension_hash != expected):
        print("Advisor rollout threads: 1 (release extension not verified)", flush=True)
        return 1
    workers = min(4, os.cpu_count() or 1)
    print(f"Advisor rollout threads: {workers} (verified ordered extension)", flush=True)
    return workers


def journal_prediction(frame, plan):
    readings = {key: frame[key] for key in ("round", "turn_index", "active_actor")}
    settlement = {}
    command = plan.get("arguments") or {}
    target = str(command.get("target"))
    before = (plan.get("before") or {}).get(target)
    samples = [row.get(target) for row in plan.get("immediate", ())]
    # Actor-state samples support a kill prediction. HP deltas do not identify native
    # damage/heal events, so leave those fields absent rather than guess.
    if before and before.get("alive") is True and samples and all(
            row and type(row.get("alive")) is bool for row in samples):
        values = [not row["alive"] for row in samples]
        settlement["kill"] = {"expected": sum(values) > len(values) / 2, "stochastic": True}
    return {"readings": readings, "settlement": settlement}


def run(connection, root, localization, native_folder=None, execution_speed_boost=True,
        rules=None, strategy_receipt=None, record_mode="detailed"):
    try:
        from combat import stages
        if localization is not None:
            os.environ["DD2_LOC_DIR"] = str(localization)
        from decision_entry import load, UnsupportedChapter
        from labels import Labels
        from observation import formal_frame

        low_priority()
        apply_execution_speed_setting(execution_speed_boost)
        sim, mapper = load(root, rules, strategy_receipt=strategy_receipt)
        if strategy_receipt is not None:
            # load verified the same extension's path, hash and ordered ABI.
            sim.advisor_workers = min(4, os.cpu_count() or 1)
            print(f"Advisor rollout threads: {sim.advisor_workers} (verified ordered extension)", flush=True)
        else:
            from dd2trainer import _sim
            manifest = Path(__file__).resolve().parents[1] / "manifest.json"
            sim.advisor_workers = configure_ordered_rollouts(_sim, sim.extension_sha256, manifest)
        labels = Labels(localization)
        log_policy_settings()
    except Exception as error:
        print(f"Advisor runtime unavailable: {error}", file=sys.stderr)
        try:
            if native_folder is not None:
                connection.send((0, {"type": "runtime", "status": "invalid"}))
            while True:
                generation, _ = connection.recv()
                connection.send((generation, {"type": "blocked", "reason": "runtime_mismatch"}))
        except (EOFError, BrokenPipeError):
            connection.close()
        return
    try:
        if native_folder is not None:
            connection.send((0, {"type": "runtime", "status": "ready"}))
        while True:
            generation, frame = connection.recv()
            try:
                frame = formal_frame(frame, native_folder)
                if frame.get("status") == "in_combat":
                    ages = {actor["id"]: actor["simulation"]["m_RoundCount"]
                            for team in frame["teams"] for actor in team["actors"]
                            if actor["type_ids"] and actor["type_ids"][-1].endswith("_corpse")
                            and type(actor["simulation"].get("m_RoundCount")) is int}
                    context = frame["simulation"]["context"]
                    evidence = {key: context[key] for key in ("items", "currency", "equipped_stagecoach_items",
                                "stagecoach_slots") if key in context}
                    connection.send((generation, {"type": "record_turn_evidence",
                                                  "turn": frame["turn_key"], "ages": ages, "context": evidence}))
                inventory = frame.get("simulation", {}).get("context", {}).get("items")
                source = "combat_inventory_read" if isinstance(inventory, list) else "conservative_inventory_unavailable"
                def evidence(plan):
                    metadata = {"strategy_path": plan.get("policy_path") or plan.get("mode")}
                    if record_mode == "detailed":
                        metadata["prediction"] = journal_prediction(frame, plan)
                    connection.send((generation, {"type": "advice_metadata", "metadata": metadata}))

                for row in stages(sim, frame, mapper, labels, early=lambda row: connection.send((generation, row)),
                                  evidence=evidence if native_folder is not None and record_mode != "off" else None):
                    if row.get("reason") == "unclear":
                        print(f'advisor unclear reason: generation={generation} skill={row["skill"]!r}', file=sys.stderr)
                    if (row.get("stage") == "final" or row["type"] == "blocked") and "advisor_memory" in frame:
                        battle = frame["turn_key"].rsplit(":", 2)[:2]
                        connection.send((generation, {"type": "memory", "battle": battle,
                                                      "value": frame["advisor_memory"],
                                                      "turn": frame["turn_key"], "reservation": source}))
                    connection.send((generation, row))
            except UnsupportedChapter:
                connection.send((generation, {"type": "blocked", "reason": "unsupported_chapter"}))
            except (ValueError, KeyError, RuntimeError, TypeError, IndexError, OverflowError) as error:
                print(f"Advisor turn unavailable: {error}", file=sys.stderr)
                connection.send((generation, {"type": "blocked", "reason": "incomplete_state"}))
    except (EOFError, BrokenPipeError):
        pass
    finally:
        connection.close()
