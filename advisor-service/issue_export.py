"""Preview and export an explicitly selected battle as a redacted issue ZIP."""
import argparse
from dataclasses import dataclass
import json
from pathlib import Path
import re
from zipfile import ZIP_DEFLATED, ZipFile

from record import forecast_summary, read_battle


CONTROLS = ("manual", "automatic", "mixed", "unknown")
OUTCOMES = ("won", "lost", "retreated", "unconfirmed")
GAPS = ("opening_frame", "native_events", "outcome", "turns", "versions", "observation",
        "native_unavailable", "invalid_native_packet", "session_ended")
MISSING = ("frame", "advice", "strategy_path", "forecast", "action_conflict", "action",
           "control", "settlement", "settlement_ambiguous")


def enum(value, values, default):
    return value if value in values else default


VERSION = re.compile(r"[0-9]{1,6}(?:\.[0-9]{1,6}){2,3}(?:-(?:rc|alpha|beta)\.[0-9]{1,3})?", re.ASCII)
SKILL = re.compile(r"[a-z][a-z0-9_]{0,63}", re.ASCII)
CHAPTERS = ("brain", "brain_extended", "lungs", "eyes", "arms", "body")


def optional_object(value):
    if value is None:
        return {}
    if not isinstance(value, dict):
        raise ValueError("invalid battle object")
    return value


def string_list(value):
    if value is None:
        return []
    if not isinstance(value, list) or any(not isinstance(item, str) for item in value):
        raise ValueError("invalid battle labels")
    return value


def public_skill(value, approved):
    if not isinstance(value, str) or not SKILL.fullmatch(value):
        return None
    base = re.sub(r"(?:_p[1-9])?(?:_u)?$", "", value)
    return value if value in approved or base in approved else None


def catalogue_skill_ids(localization):
    # The broker runs without the policy package. Accept only literal skill keys
    # followed by a message ID, never translations or unrecognized PO syntax.
    approved = {"pass", "pass_heal", "pass_stress", "move_forward", "move_back"}
    pending = None
    with (Path(localization) / "zh_CN.po").open(encoding="utf-8-sig") as source:
        for line in source:
            if pending and line.startswith('msgid "'):
                approved.add(pending)
            pending = None
            if line.startswith('msgctxt "skill_name_'):
                key = line.rstrip().removeprefix('msgctxt "skill_name_')
                if key.endswith('"') and SKILL.fullmatch(key[:-1]):
                    pending = key[:-1]
    return approved


def redact(battle, approved_skills=()):
    """Construct a new payload. Never copy arbitrary text or nested source objects."""
    turns = []
    rows = battle.get("turns", [])
    if not isinstance(rows, list) or any(not isinstance(row, dict) for row in rows):
        raise ValueError("invalid battle turns")
    for row in rows:
        advice = optional_object(row.get("advice"))
        actual = optional_object(row.get("action"))
        confirmed = row.get("confirmation") == "confirmed"
        compared = confirmed and all(key in advice and key in actual for key in ("actor", "target", "skill"))
        turns.append(dict(
            turn=len(turns) + 1,
            control=enum(row.get("control"), CONTROLS, "unknown"),
            confirmed=confirmed,
            advice_matches=all(advice[key] == actual[key] for key in ("actor", "target", "skill")) if compared else None,
            forecast=forecast_summary(advice.get("forecast")),
            settlement_present=bool(row.get("settlement")),
            missing=[key for key in MISSING if key in string_list(row.get("missing"))]))
        for label, action in (("advised_skill", advice), ("actual_skill", actual)):
            skill = public_skill(action.get("skill"), approved_skills)
            if skill is not None:
                turns[-1][label] = skill
        chapter = enum(advice.get("nativeChapter"), CHAPTERS, None)
        if chapter is not None:
            turns[-1]["chapter"] = chapter
    terminal = optional_object(battle.get("terminal"))
    versions = optional_object(battle.get("versions"))
    exported = dict(export_version=1, mode=enum(battle.get("mode"), ("summary", "detailed"), "legacy"),
                control=enum(battle.get("control"), CONTROLS, "unknown"),
                outcome=enum(terminal.get("outcome"), OUTCOMES, "unconfirmed"),
                complete=battle.get("complete") is True,
                gaps=[key for key in GAPS if key in string_list(battle.get("gaps"))], turns=turns)
    safe_versions = {key: version for key in ("advisor", "game")
                     if isinstance(version := versions.get(key), str) and VERSION.fullmatch(version)}
    if safe_versions:
        exported["versions"] = safe_versions
    return exported


@dataclass(frozen=True)
class IssueExport:
    """The same sanitized bytes are used for preview and ZIP creation."""
    payload: bytes

    def preview(self):
        return {
            "battle.json": "战斗方式、结局、缺口、版本、章节、技能标识、逐行动作确认与建议是否一致、预测指标、结算有无",
        }

    def write(self, destination):
        destination = Path(destination)
        output = destination.open("xb")
        try:
            with output, ZipFile(output, "w", compression=ZIP_DEFLATED) as bundle:
                bundle.writestr("battle.json", self.payload)
        except (OSError, ValueError):
            destination.unlink(missing_ok=True)
            raise


def prepare_export(path, number, *, approved_skills=()):
    battle = read_battle(Path(path), number)
    payload = json.dumps(redact(battle, approved_skills), ensure_ascii=True, allow_nan=False, indent=2)
    return IssueExport(payload.encode("ascii") + b"\n")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("log", type=Path)
    parser.add_argument("battle", type=int)
    parser.add_argument("destination", type=Path)
    args = parser.parse_args()
    export = prepare_export(args.log, args.battle)
    for name, details in export.preview().items():
        print(f"{name}  {details}", flush=True)
    export.write(args.destination)


if __name__ == "__main__":
    main()
