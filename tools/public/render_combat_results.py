"""Render the tables and charts in both languages from the published simulation summary."""
import argparse
import json
import re
from pathlib import Path


ROOT = Path(__file__).resolve().parents[2]
START = "<!-- combat-results:start -->"
END = "<!-- combat-results:end -->"


def format_rate(wins, trials, precision=0):
    return f"{wins}/{trials} ({wins / trials:.{precision}%})"


def rate(wins, trials, precision):
    return f"{wins / trials:.{precision}%}"


def precision_of(row):
    return 1 if row["id"] == "regular" else 0


def home_rows(data):
    """Rows for the current strategy. Comparisons between earlier versions stay on the conditions page."""
    return [row for row in data["rows"] if row.get("home", True)]


def render(data, language, conditions):
    """The README gets the numbers; the conditions page gets how each row was set up."""
    heading = (("章节", "场景"), ("Chapter", "Fight"))[language]
    heading += ((("测试条件",), ("Conditions",)) if conditions else
                (("改进前胜率（胜场）", "现行胜率（胜场）", "场数"),
                 ("Before: win rate (wins)", "After: win rate (wins)", "Fights")))[language]
    table = ["| " + " | ".join(heading) + " |", "| " + " | ".join(["---"] * len(heading)) + " |"]
    for row in data["rows"] if conditions else home_rows(data):
        cells = [row["chapter"][language], row["fight"][language]]
        if conditions:
            cells.append(row["conditions"][language])
        else:
            precision, trials = precision_of(row), row["trials"]
            result = lambda wins: f"{rate(wins, trials, precision)} ({wins})"
            cells.append(result(row["control"]) if "control" in row else "—")
            cells.append(result(row["wins"]))
            unit = ("对" if "control" in row else "场", "pairs" if "control" in row else "fights")[language]
            cells.append(f"{trials} {unit}")
        table.append("| " + " | ".join(cells) + " |")
    return "\n".join(table)


def chart(data, language):
    """A static dumbbell chart with its own background, readable in light and dark themes."""
    title = ("离线模拟胜率（固定队伍，不等于实际游玩胜率）",
             "Offline simulated win rate (fixed parties, not live play)")[language]
    before, after = (("改进前", "现行打法"), ("Before", "After"))[language]
    left, right, top, step = 300, 760, 86, 30
    rows = home_rows(data)
    height = top + step * len(rows) + 34
    font = 'font-family="system-ui, sans-serif"'
    out = [f'<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 900 {height}" width="900" height="{height}" '
           f'role="img" aria-label="{title}">',
           f'<rect width="900" height="{height}" rx="10" fill="#fcfcfb"/>',
           f'<text x="20" y="30" {font} font-size="17" font-weight="600" fill="#0b0b0b">{title}</text>',
           f'<circle cx="26" cy="54" r="5" fill="#9b998f"/>',
           f'<text x="37" y="59" {font} font-size="13" fill="#52514e">{before}</text>',
           f'<circle cx="136" cy="54" r="5" fill="#2a78d6"/>',
           f'<text x="147" y="59" {font} font-size="13" fill="#52514e">{after}</text>']
    bottom = top + step * len(rows) - 8
    for percent in (0, 25, 50, 75, 100):
        x = left + (right - left) * percent // 100
        out += [f'<line x1="{x}" y1="{top - 14}" x2="{x}" y2="{bottom}" stroke="#e4e2dc" stroke-width="1"/>',
                f'<text x="{x}" y="{bottom + 22}" {font} font-size="12" text-anchor="middle" fill="#6b6a65">{percent}%</text>']
    for index, row in enumerate(rows):
        y = top + step * index
        name = f'{row["chapter"][language]} · {row["fight"][language]}'
        precision, trials = precision_of(row), row["trials"]
        at = lambda wins: f"{left + (right - left) * wins / trials:.1f}"
        out.append(f'<text x="{left - 14}" y="{y + 4}" {font} font-size="12.5" text-anchor="end" fill="#0b0b0b">{name}</text>')
        label = rate(row["wins"], trials, precision)
        if "control" in row:
            out += [f'<line x1="{at(row["control"])}" y1="{y}" x2="{at(row["wins"])}" y2="{y}" stroke="#c3c1b8" stroke-width="3"/>',
                    f'<circle cx="{at(row["control"])}" cy="{y}" r="5" fill="#9b998f"/>']
            label = f'{rate(row["control"], trials, precision)} → {label}'
        out += [f'<circle cx="{at(row["wins"])}" cy="{y}" r="5" fill="#2a78d6" stroke="#fcfcfb" stroke-width="1.5"/>',
                f'<text x="{right + 18}" y="{y + 4}" {font} font-size="12.5" fill="#0b0b0b">{label}</text>']
    return "\n".join(out + ["</svg>"]) + "\n"


def refresh(check=False):
    data = json.loads((ROOT / "docs/public/combat-results.json").read_text(encoding="utf-8"))
    from check_public import PUBLIC_AUTHOR, RELEASE_URL

    stale = []
    # Keep the six player-facing links usable directly in a checkout.
    for stem in ("README", "advisor-mod/README", "docs/release-notes-0.x"):
        for suffix in (".md", ".en.md"):
            doc = ROOT / (stem + suffix)
            content = doc.read_text(encoding="utf-8")
            updated, count = re.subn(r"https://github\.com/" + re.escape(PUBLIC_AUTHOR) + r"/[\w.-]+/releases\b",
                                     RELEASE_URL, content)
            if count != 1:
                raise ValueError(f"Expected one release link in {doc.relative_to(ROOT)}")
            if updated != content:
                if check:
                    stale.append(doc.relative_to(ROOT))
                else:
                    doc.write_text(updated, encoding="utf-8")
    def update(path, updated):
        if not path.is_file() or path.read_text(encoding="utf-8") != updated:
            if check:
                stale.append(path.relative_to(ROOT))
            else:
                path.write_text(updated, encoding="utf-8", newline="\n")

    for language, suffix in enumerate((".md", ".en.md")):
        for stem, conditions in (("README", False), ("docs/public/combat-results", True)):
            path = ROOT / (stem + suffix)
            content = path.read_text(encoding="utf-8")
            before, separator, body = content.partition(START)
            _, close, after = body.partition(END)
            if not separator or not close or START in body or END in after:
                raise ValueError(f"Expected one results block in {path.relative_to(ROOT)}")
            update(path, before + START + "\n\n" + render(data, language, conditions) + "\n\n" + END + after)
        update(ROOT / f"docs/public/winrate-{('zh', 'en')[language]}.svg", chart(data, language))
    return stale


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--check", action="store_true")
    if stale_files := refresh(parser.parse_args().check):
        parser.exit(1, "Outdated results: " + ", ".join(map(str, stale_files)) + "\n")
