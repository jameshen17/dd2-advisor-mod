"""Record local turn evidence, matching only same-battle observations."""
import json
import os
from threading import Lock, Thread

from advisor_read_channel import send_request
from record import MAX_BATTLE_BYTES, RECORDING_MODES, battle_path, forecast_summary, recording_identity


ACTION_FIELDS = ("turn_seq", "actor", "target", "skill")
VERSION_KEYS = ("game", "probe", "native_action", "advisor", "protocol", "broker",
                "worker", "simulator", "strategy", "rules")


def versions_from(source):
    return {key: source[key] for key in VERSION_KEYS
            if type(source.get(key)) in (int, str) and 0 < len(str(source[key])) <= 128}


CONTEXT_EVIDENCE = ("items", "currency", "equipped_stagecoach_items", "stagecoach_slots")
REPLAY_EVENTS = {"skill_result", "turn_order", "EventActorHealthDamage", "EventActorHealthHeal",
                 "EventActorDeath", "EventStressHeal", "stress_damage"}


def same_action(a, b):
    return all(a.get(key) == b.get(key) for key in ACTION_FIELDS)


def pass_variant(action, before):
    if (before is None or action.get("skill") != "pass" or action.get("target") != 0
            or action.get("actor") != before["active_actor"]):
        return action
    skills = {row["skill"] for row in before["legal_actions"] if row["action"] == "pass"
              and not row["forced"] and action["actor"] in row["targets"]}
    return {**action, "skill": next(iter(skills))} if len(skills) == 1 else action


def summary(frame):
    result = {key: frame[key] for key in ("round", "active_actor", "turn_index", "teams",
                "legal_actions", "simulation", "turn_order", "game_version", "last_action") if key in frame}
    simulation = result["simulation"]
    result["simulation"] = {**simulation, "context": {
        key: value for key, value in simulation["context"].items() if key not in CONTEXT_EVIDENCE}}
    return result


def summarize_terminal(raw, hero_ids=()):
    terminal = {name: raw.get(name) for name in
                ("reason", "fight_complete", "sequence_complete", "retreated",
                 "configuration", "configuration_index", "expedition_boss")}
    terminal["actors"] = [
        {name: unit.get(name) for name in ("actor", "class_id", "team", "hp",
                                          "max_hp", "stress", "dead")}
        for unit in raw.get("actors", ())
    ]
    by_id = {unit["actor"]: unit for unit in terminal["actors"]}
    heroes = set(hero_ids) | set(raw.get("hero_ids", ())) | {
        unit["actor"] for unit in terminal["actors"] if unit["team"] == 0}
    if terminal["retreated"]:
        terminal["outcome"] = "retreated"
    elif raw.get("outcome") == "lost" or heroes and all(
            by_id.get(uid, {}).get("dead") is True for uid in heroes):
        terminal["outcome"] = "lost"
    elif terminal["fight_complete"]:
        terminal["outcome"] = "won"
    else:
        terminal["outcome"] = "unconfirmed"
    return terminal


class Battle:
    def __init__(self, first):
        self.frames = {}
        self.observed_after = {}
        self.turns = {}
        self.selections = {}
        self.receipts = {}
        self.conflicts = set()
        self.policy_memory = {}
        self.inventory_sources = {}
        self.incomplete = first["round"] != 1 or first["turn_index"] != 0
        self.first = None
        self.latest = None
        self.cursor = 0
        self.heroes = set()
        self.opening = None
        self.skill_results = []
        self.combat_events = []
        self.context_by_turn = {}
        self.gaps = set()
        self.versions = {}
        self.action_log_complete = False
        if self.incomplete:
            self.gaps.add("opening_frame")

    def observe(self, frame):
        seq = int(frame["turn_key"].rsplit(":", 1)[1])
        if seq in self.frames:
            return
        if self.latest is not None:
            previous = frame.get("advisor_snapshot", {}).get("last_action") or frame.get("last_action")
            if previous and previous.get("turn_seq") == self.latest:
                previous = pass_variant(previous, self.frames.get(self.latest))
                self.observed_after[self.latest] = (previous, summary(frame))
                self.record_action(previous)
            else:
                self.incomplete = True
        if self.first is None:
            self.first = seq
        self.versions.update(versions_from({"game": frame.get("game_version")}))
        self.heroes.update(unit["id"] for side in frame["teams"] if side["team"] == 0
                           for unit in side["actors"] if unit["alive"])

        self.frames[seq] = summary(frame)
        context = {key: value for key, value in frame["simulation"]["context"].items() if key in CONTEXT_EVIDENCE}
        if context:
            self.context_by_turn[seq] = context
        self.latest = seq

    def context_changes(self):
        previous = {}
        changes = {}
        for seq in sorted(self.frames):
            context = self.context_by_turn.get(seq, {})
            if context != previous:
                changes[seq] = previous = context
        return changes

    def record_action(self, row):
        kind = row.get("type")
        if kind == "skill_result":
            self.skill_results.append({key: value for key, value in row.items() if key != "battle"})
            return
        if kind in REPLAY_EVENTS:
            self.combat_events.append({key: value for key, value in row.items() if key != "battle"})
            return
        if kind == "action_execution":
            if row.get("status") != "executed":
                return
            actual = row.get("probe_receipt") or row
        elif kind in (None, "observed_selection"):
            actual = row
        else:
            return
        seq = actual.get("turn_seq")
        if type(seq) is not int or seq <= 0 or not actual.get("skill"):
            return
        actual = pass_variant(actual, self.frames.get(seq))
        previous = self.selections.get(seq)
        if previous is not None:
            previous = pass_variant(previous, self.frames.get(seq))
        if previous is not None and not same_action(previous, actual):
            self.conflicts.add(seq)
            self.incomplete = True
            return
        if kind == "action_execution":
            self.receipts[seq] = row
        if previous is None or kind == "observed_selection":
            self.selections[seq] = actual

    def result(self, terminal):
        records = []
        for seq in sorted(self.frames.keys() | self.selections.keys() | self.turns.keys()):
            action = self.selections.get(seq) if seq not in self.conflicts else None
            before = self.frames.get(seq)
            if action:
                action = pass_variant(action, before)
            after = None
            if seq in self.observed_after and action:
                receipt, following = self.observed_after[seq]
                if same_action(receipt, action):
                    after = following
            if action and seq == self.latest and terminal is not None:
                after = {"actors": terminal.get("actors"), "fight_complete": terminal.get("fight_complete")}
            receipt = self.receipts.get(seq)
            observed = action and action.get("type") == "observed_selection"
            matched = bool(before and action and (after or receipt or observed)
                           and before["active_actor"] == action["actor"]
                           and any(row["skill"] == action["skill"] and (
                                   action["target"] in row["targets"] or
                                   action["target"] == 0 and row["action"] == "pass")
                                   for row in before["legal_actions"]))
            advice = self.turns.get(seq)
            control = ("automatic" if matched and receipt else
                       "manual" if matched and self.action_log_complete else "unknown")
            missing = []
            if before is None:
                missing.append("frame")
            if not advice or advice.get("type") != "advice":
                missing.append("advice")
            else:
                if not advice.get("strategy_path"):
                    missing.append("strategy_path")
                if not {"samples", "win"} <= forecast_summary(advice.get("forecast")).keys():
                    missing.append("forecast")
            if not matched:
                missing.append("action_conflict" if seq in self.conflicts else "action")
            if control == "unknown":
                missing.append("control")
            records.append(dict(turn=seq, before=before, advice=advice, action=action,
                                control=control, missing=missing,
                                receipt=(receipt or action) if matched else None,
                                after=after if matched else None, reservation=self.inventory_sources.get(seq),
                                confirmation="confirmed" if matched else "unconfirmed"))
        self.attach_settlements(records)
        return records

    def attach_settlements(self, rows):
        # Exact coordinates plus the action identity. Repeated items or multi-phase
        # results can be ambiguous, so leave them unpaired when uniqueness fails.
        by_action = {}
        for row in rows:
            before, action = row["before"], row["action"]
            if row["confirmation"] == "confirmed":
                key = (before["round"], before["turn_index"], action["actor"], action["skill"])
                by_action.setdefault(key, []).append(row)
        paired = {}
        for event in self.skill_results:
            key = tuple(event.get(name) for name in ("round", "turn_index", "actor", "skill"))
            targets = event.get("targets") or []
            candidates = [row for row in by_action.get(key, ()) if row["action"]["target"] in targets]
            if len(candidates) == 1:
                paired.setdefault(candidates[0]["turn"], []).append(event)
        for row in rows:
            events = paired.get(row["turn"], [])
            row["settlement"] = events[0] if len(events) == 1 else None
            if len(events) != 1:
                row["missing"].append("settlement" if not events else "settlement_ambiguous")


def compact_turn(row):
    before, advice, action, settlement = (row[name] for name in ("before", "advice", "action", "settlement"))
    return dict(turn=row["turn"], control=row["control"], missing=row["missing"],
                confirmation=row["confirmation"],
                before={key: before[key] for key in ("round", "turn_index", "active_actor")} if before else None,
                advice=({**{key: advice[key] for key in ("type", "stage", "reason", "actor", "skill", "target",
                                                        "strategy_path", "prediction", "nativeChapter") if key in advice},
                         "forecast": forecast_summary(advice.get("forecast"))} if advice else None),
                action={key: action.get(key) for key in ACTION_FIELDS} if action else None,
                settlement={key: settlement.get(key) for key in ("event_sequence", "results")} if settlement else None)


class Journal:
    def __init__(self, native_folder, record_path, stop, *, mode="summary", versions=None,
                 max_bytes=MAX_BATTLE_BYTES):
        if mode not in RECORDING_MODES:
            raise ValueError("invalid recording mode")
        self.folder = native_folder
        self.mode = mode
        self.path = battle_path(record_path) if record_path and mode != "off" else None
        self.versions = versions_from(versions or {})
        self.max_bytes = max_bytes
        self.write_status = "active" if self.path else "disabled"
        self.stop = stop
        self.lock = Lock()
        self.write_lock = Lock()
        self.identity = None
        self.battles = {}
        self.current = None
        self.completed = set()
        self.thread = Thread(target=self.poll, daemon=True)

    def start(self):
        self.thread.start()

    def join(self):
        self.thread.join()

    def observe(self, frame):
        stream, battle, _ = frame["turn_key"].rsplit(":", 2)
        key = (stream, battle)
        with self.lock:
            self.current = key
            if key in self.completed:
                return
            if key not in self.battles:
                self.battles[key] = Battle(frame)
            self.battles[key].observe(frame)

    def advice(self, frame, result, *, strategy_path=None, prediction=None):
        key = tuple(frame["turn_key"].rsplit(":", 2)[:2])
        if result["type"] in ("advice", "blocked"):
            with self.lock:
                if key in self.battles:
                    seq = int(frame["turn_key"].rsplit(":", 1)[1])
                    suggestions = self.battles[key].turns
                    previous = suggestions.get(seq)
                    if previous is None or result.get("stage") == "final":
                        evidence = {}
                        if strategy_path is not None:
                            evidence["strategy_path"] = strategy_path
                        if prediction is not None:
                            evidence["prediction"] = prediction
                        suggestions[seq] = {**result, **evidence}

    def memory(self, frame):
        key = tuple(frame["turn_key"].rsplit(":", 2)[:2])
        with self.lock:
            battle = self.battles.get(key)
            if not battle:
                return {"advisor_memory_incomplete": True}
            return {"advisor_memory": battle.policy_memory,
                    "advisor_memory_incomplete": battle.incomplete}

    def remember(self, key, memory, turn, source):
        with self.lock:
            battle = self.battles.get(tuple(key))
            if battle:
                battle.policy_memory = memory
                battle.inventory_sources[int(turn.rsplit(":", 1)[1])] = source

    def record_turn_evidence(self, turn, ages, context):
        stream, battle_id, seq = turn.rsplit(":", 2)
        with self.lock:
            battle = self.battles.get((stream, battle_id))
            before = battle.frames.get(int(seq)) if battle else None
            if before and ages:
                before["teams"] = [dict(side, actors=[
                    dict(actor, simulation={**actor["simulation"], "m_RoundCount": ages[actor["id"]]})
                    if actor["id"] in ages else actor for actor in side["actors"]]) for side in before["teams"]]
            if before:
                battle.context_by_turn[int(seq)] = context

    def stop_recording(self):
        with self.write_lock:
            self.path = None
            self.mode = "off"
            self.write_status = "disabled"

    def write(self, key, battle, terminal):
        with self.write_lock:
            self._write(key, battle, terminal)

    def _write(self, key, battle, terminal):
        if self.path is None or self.write_status == "limit":
            return
        rows = battle.result(terminal)
        sources = {row["control"] for row in rows}
        control = ("mixed" if {"automatic", "manual"} <= sources else
                   next(iter(sources)) if len(sources) == 1 else "unknown")
        versions = {**self.versions, **battle.versions}
        gaps = set(battle.gaps)
        if not terminal or terminal["outcome"] == "unconfirmed":
            gaps.add("outcome")
        if not rows:
            gaps.add("turns")
        if battle.incomplete:
            gaps.add("observation")
        missing_versions = sorted(set(VERSION_KEYS) - versions.keys())
        if missing_versions:
            gaps.add("versions")
        data = dict(recording_version=2, mode=self.mode, control=control, versions=versions,
                    missing_versions=missing_versions, gaps=sorted(gaps),
                    complete=not gaps and not any(row["missing"] for row in rows),
                    terminal=terminal, memory_incomplete=battle.incomplete or
                    bool(battle.selections.keys() - battle.frames.keys()))
        if self.mode == "detailed":
            data.update(opening=battle.opening, skill_results=battle.skill_results, turns=rows,
                        combat_events=battle.combat_events, combat_context_changes=battle.context_changes())
        else:
            data.update(turns=[compact_turn(row) for row in rows])
            if terminal:
                data["terminal"] = {key: terminal[key] for key in ("reason", "outcome", "fight_complete",
                                                                   "sequence_complete", "retreated")}
        try:
            line = (json.dumps(data, ensure_ascii=True, separators=(",", ":"), allow_nan=False) + "\n").encode("ascii")
            if len(line) > self.max_bytes:
                self.write_status = "oversized_battle"
                return
            if self.identity is not None and recording_identity(self.path) != self.identity:
                raise ValueError("battle journal changed")
            first = self.identity is None
            failed = False
            with self.path.open("xb" if first else "r+b", buffering=0) as output:
                opened = os.fstat(output.fileno())
                owner = [opened.st_dev, opened.st_ino]
                current = recording_identity(self.path)
                if (not current or current[:2] != owner or (first and current[2])
                        or (not first and current != self.identity)):
                    raise ValueError("battle journal changed")
                offset = output.seek(0, 2)
                if offset + len(line) > self.max_bytes:
                    self.write_status = "limit"
                    return
                try:
                    if output.write(line) != len(line):
                        raise OSError("short battle journal write")
                except OSError:
                    output.truncate(offset)
                    failed = True
            # Windows can update the modification time when the handle closes.
            expected = offset if failed else offset + len(line)
            current = recording_identity(self.path)
            if not current or current[:3] != [*owner, expected]:
                raise ValueError("battle journal changed")
            if failed and first:
                self.path.unlink()
            else:
                self.identity = current
            if failed:
                raise OSError("battle journal write rolled back")
            self.write_status = "active"
        except (OSError, TypeError, ValueError):
            self.write_status = "error"

    def poll_battle(self, key, battle):
        try:
            packet = send_request(self.folder, "advisor-journal.json",
                                  {"operation": "battle_journal", "battle": key[1],
                                   "after": battle.cursor,
                                   "include_opening": self.mode == "detailed" and battle.opening is None}, timeout=1)
        except (OSError, ValueError):
            return None
        with self.lock:
            if not isinstance(packet, dict):
                return None
            if packet.get("status") == "ok" and packet.get("battle") == key[1]:
                if isinstance(packet.get("opening"), dict):
                    battle.opening = packet["opening"]
                if isinstance(packet.get("versions"), dict):
                    battle.versions.update(versions_from(packet["versions"]))
                if packet["gap"]:
                    battle.gaps.add("native_events")
                    battle.incomplete = True
                battle.cursor = packet["next_cursor"]
                for row in packet["events"]:
                    if row.get("battle", key[1]) == key[1]:
                        battle.record_action(row)
                receipt = packet.get("last_action")
                if receipt and receipt.get("battle") == key[1]:
                    battle.record_action(receipt)
                if battle.cursor == packet["last_event"] and packet["terminal"]:
                    battle.action_log_complete = not battle.gaps.intersection({"native_events", "invalid_native_packet"})
                    terminal = summarize_terminal(packet["terminal"], battle.heroes)
                    self.completed.add(key)
                    return self.battles.pop(key), terminal
            elif key != self.current and packet.get("status") == "battle_unavailable":
                battle.incomplete = True
                battle.gaps.add("native_unavailable")
                return self.battles.pop(key), None
        return None

    def poll(self):
        while not self.stop.wait(.65):
            with self.lock:
                pending = list(self.battles.items())
            for key, battle in pending:
                if self.stop.is_set():
                    break
                try:
                    finished = self.poll_battle(key, battle)
                except (KeyError, TypeError, ValueError, AttributeError, IndexError):
                    with self.lock:
                        battle.gaps.add("invalid_native_packet")
                        battle.incomplete = True
                    continue
                if finished is not None:
                    self.write(key, *finished)
        with self.lock:
            pending = list(self.battles.items())
            self.battles.clear()
        for key, battle in pending:
            battle.gaps.add("session_ended")
            battle.incomplete = True
            self.write(key, battle, None)
