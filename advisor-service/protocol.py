"""One bounded v1 envelope per atomic file or replay line."""
import json
import re
from math import isfinite

MAX_SIZE = 65536
TYPES = {"context", "pending", "advice", "blocked", "revoke"}


def unique_pairs(pairs):
    obj = {}
    for key, value in pairs:
        if key in obj:
            raise ValueError("duplicate key")
        obj[key] = value
    return obj


def invalid_number(value):
    raise ValueError("non-finite number")


def finite_number(value):
    number = float(value)
    if not isfinite(number):
        return invalid_number(value)
    return number


def decode(data):
    if len(data) > MAX_SIZE:
        raise ValueError("oversize")
    row = json.loads(data.decode("utf-8"), object_pairs_hook=unique_pairs,
                     parse_constant=invalid_number, parse_float=finite_number)
    if not isinstance(row, dict):
        raise ValueError("object required")

    def integer(key, low=1, high=2**63 - 1):
        if type(row.get(key)) is not int or not low <= row[key] <= high:
            raise ValueError(key)

    def string(key, high=128, low=1):
        value = row.get(key)
        if not isinstance(value, str) or not low <= len(value.encode("utf-16-le")) // 2 <= high:
            raise ValueError(key)

    integer("v", 1, 1)
    string("type")
    kind = row["type"]
    if kind not in TYPES:
        raise ValueError("type")
    string("session")
    string("key", 256)
    integer("epoch")
    integer("ping")
    if "fingerprint" in row:
        string("fingerprint", 64)
        if not re.fullmatch("[a-f0-9]{64}", row["fingerprint"]):
            raise ValueError("fingerprint")
    if "job" in row:
        integer("job")
    if kind == "context":
        string("selected", low=0)
    if kind == "advice":
        integer("rev", 1, 2)
        if row.get("stage") != {1: "initial", 2: "final"}[row["rev"]]:
            raise ValueError("stage")
        integer("actor", high=2**32 - 1)
        integer("target", high=2**32 - 1)
        string("skill")
        for key in ("actorName", "targetName", "skillName", "explanation", "explanationDetail"):
            if key in row:
                string(key, high=256)
        if "action" in row:
            if row["rev"] != 2 and row.get("reason") != "policy":
                raise ValueError("stage")
            string("action")
        if "item" in row and (type(row["item"]) is not bool or "action" not in row):
            raise ValueError("item")
        if "lockDecision" in row and type(row["lockDecision"]) is not bool:
            raise ValueError("lockDecision")
        if "alternate" in row:
            alternate = row["alternate"]
            if row["rev"] != 2 or not isinstance(alternate, dict):
                raise ValueError("alternate")
            for key, minimum in (("skillName", 1), ("targetName", 0)):
                value = alternate.get(key)
                if not isinstance(value, str) or not minimum <= len(value.encode("utf-16-le")) // 2 <= 256:
                    raise ValueError(f"alternate.{key}")
            win = alternate.get("win")
            if type(win) not in (int, float) or not 0 <= win <= 1:
                raise ValueError("alternate.win")
        if "forecast" in row:
            forecast = row["forecast"]
            if (row["rev"] != 2 and not row.get("lockDecision")) or not isinstance(forecast, dict):
                raise ValueError("forecast")
            n = forecast.get("samples")
            if type(n) is not int or not 1 <= n <= 100000 or "win" not in forecast:
                raise ValueError("samples")
            if "rounds" in forecast and (type(forecast["rounds"]) not in (int, float) or
                                         not 0 <= forecast["rounds"] <= 400):
                raise ValueError("rounds")
            for key in ("win", "clean", "anyDeath", "hp", "stress"):
                if key in forecast and (type(forecast[key]) not in (int, float) or not 0 <= forecast[key] <= 1):
                    raise ValueError(key)
            if forecast.get("clean", 0) > forecast["win"]:
                raise ValueError("clean")
    if kind in ("advice", "blocked"):
        string("reason")
    return row


def encode(row):
    data = json.dumps(row, ensure_ascii=True, allow_nan=False, separators=(",", ":")).encode("utf-8")
    decode(data)
    return data
