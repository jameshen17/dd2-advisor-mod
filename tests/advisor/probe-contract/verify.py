"""Verify the real wire output and summarize archive coverage independently."""
import argparse
from collections import Counter
import json
from pathlib import Path
import sys
from unittest.mock import patch

HERE = Path(__file__).resolve().parent
ROOT = HERE.parents[2]
sys.path[:0] = [str(ROOT / "advisor-service"), str(ROOT / "windows-mcp")]
from observation import ObservationFile, project
from probe_pipe import PROBE_VERSION, ProbeCache


def survey(archive):
    counts, actions = Counter(), Counter()
    with archive.open(encoding="utf-8-sig") as source:
        for line in source:
            if not line.strip():
                continue
            row = json.loads(line)
            if row.get("event") != "turn":
                continue
            frame = row["frame"]
            simulation = frame.get("simulation") or {}
            context = (simulation.get("context") or {}).get("ctx") or {}
            scenario = simulation.get("scenario") or {}
            configs = scenario.get("m_BattleConfigurations") or []
            index = scenario.get("m_CurrentBattleConfigurationIndex")
            config = configs[index] if type(index) is int and 0 <= index < len(configs) else "(unavailable)"
            key = "|".join(str(value or "(unavailable)") for value in (context.get("boss"), context.get("biome"), config))
            counts[key] += 1
            for legal in frame.get("legal_actions") or ():
                value = legal.get("auto_self")
                actions["auto_self_true" if value is True else "auto_self_false" if value is False else "auto_self_missing"] += 1
    return {"file": archive.name, "frames": sum(counts.values()), "scenarios": dict(counts), "legal": dict(actions)}


def verify_wire(path):
    with path.open(encoding="utf-8") as source:
        state, changed, inactive, ended = map(json.loads, source)
    now = changed["heartbeat_at_ms"] / 1000
    cache = ProbeCache(lambda: now)
    cache.ingest(state)
    assert cache.read(coach=True)["seq"] == state["seq"]
    cache.ingest(changed)
    assert cache.read(coach=True)["selected_skill"] == "strike"
    for old in (state, dict(changed, selected_skill="obsolete")):
        cache.ingest(old)
        assert cache.read(coach=True)["selected_skill"] == "strike"
    stale = ProbeCache(lambda: now + 5)
    stale.ingest(changed)
    assert stale.read(coach=True) is None
    cache.ingest(inactive)
    assert cache.read(coach=True) is None and cache.read(coach=True, include_inactive=True)["kind"] == "inactive"
    cache.ingest(ended)
    assert cache.read(coach=True, include_inactive=True)["kind"] == "battle_end"
    try:
        cache.ingest(dict(state, plugin_version="9.9.9"))
    except ValueError:
        pass
    else:
        raise AssertionError("unknown heartbeat version accepted")
    observation = path.with_name("contract-observation.json")
    observation.write_text(json.dumps(changed), encoding="utf-8")
    with patch("observation.time", return_value=now):
        assert ObservationFile(observation).read() == project(changed)
    legacy = ProbeCache(lambda: now)
    legacy.ingest(dict(state, plugin_version="0.1.2"))
    assert legacy.read(coach=True)["seq"] == state["seq"]
    assert state["plugin_version"] == PROBE_VERSION


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("wire", type=Path)
    parser.add_argument("coverage", type=Path)
    parser.add_argument("--archive", action="append", type=Path)
    args = parser.parse_args()
    verify_wire(args.wire)
    summaries = [survey(archive) for archive in args.archive or ()]
    args.coverage.write_text(json.dumps({"archives": summaries}), encoding="utf-8")
    print("PASS broker_freshness_duplicates_and_legacy")
    print(f"Surveyed {sum(archive['frames'] for archive in summaries)} archive turns (coverage only).")


if __name__ == "__main__":
    main()
