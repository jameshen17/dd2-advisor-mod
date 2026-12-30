"""Check bilingual public docs, links and generated result tables."""

from collections import Counter
import json
from pathlib import Path
import re
import subprocess
import sys
import unittest
from urllib.parse import unquote, urlsplit


ROOT = Path(__file__).resolve().parents[2]
ALLOWLIST = ROOT / "tools/public/source-allowlist.json"
HEADINGS = re.compile(r"^(#{1,6}) +(.+)$", re.MULTILINE)
LINKS = re.compile(r"!?\[[^\]\n]*\]\(([^)\s]+)\)")
NUMBERS = re.compile(r"\d+(?:[.,]\d+)*")
FENCES = re.compile(r"^(?:`{3,}|~{3,}).*?$", re.MULTILINE)


def visible_markdown(document):
    return re.sub(r"<!--.*?-->", "", document, flags=re.DOTALL)


def headings(document):
    open_fence = False
    result = []
    for line in document.splitlines():
        if FENCES.fullmatch(line):
            open_fence = not open_fence
        elif not open_fence and (match := HEADINGS.fullmatch(line)):
            result.append((len(match[1]), match[2]))
    return result


def numbers(document):
    unlinked = LINKS.sub(lambda m: m[0].split("](", 1)[0], document)
    return Counter(NUMBERS.findall(unlinked))


class PublicDocs(unittest.TestCase):
    def test_generated_results(self):
        subprocess.run([sys.executable, "-B", str(ROOT / "tools/public/render_combat_results.py"),
                        "--check"], check=True, cwd=ROOT)

    def test_bilingual_docs(self):
        paths = set(json.loads(ALLOWLIST.read_text(encoding="utf-8"))["files"])
        chinese = {name for name in paths if name.endswith(".md") and not name.endswith(".en.md")}
        english = {name for name in paths if name.endswith(".en.md")}
        translated = {name.removesuffix(".md") + ".en.md" for name in chinese - {"LICENSE.zh-CN.md"}}
        self.assertEqual(english, translated | {"LICENSE.en.md"})
        for file in sorted(chinese):
            other = "LICENSE.en.md" if file == "LICENSE.zh-CN.md" else file.removesuffix(".md") + ".en.md"
            with self.subTest(file=file):
                left = visible_markdown((ROOT / file).read_text(encoding="utf-8"))
                right = visible_markdown((ROOT / other).read_text(encoding="utf-8"))
                self.assertIn(f"]({Path(other).name})", left)
                self.assertIn(f"]({Path(file).name})", right)
                self.assertEqual([level for level, _ in headings(left)], [level for level, _ in headings(right)])
                self.assertEqual(numbers(left), numbers(right))
                for name, document in ((file, left), (other, right)):
                    for target in LINKS.findall(document):
                        uri = urlsplit(target)
                        if uri.scheme:
                            self.assertEqual(uri.scheme, "https")
                            continue
                        self.assertFalse(uri.netloc)
                        path = ROOT / name if not uri.path else ROOT / Path(name).parent / unquote(uri.path)
                        self.assertIn(path.resolve().relative_to(ROOT).as_posix(), paths)
                        self.assertTrue(path.is_file(), f"{name} links to {target}")
                        if uri.fragment:
                            anchors = {
                                re.sub(r"[^\w-]", "", title.lower().replace(" ", "-"))
                                for _, title in headings(path.read_text(encoding="utf-8"))
                            }
                            self.assertIn(unquote(uri.fragment), anchors)

        for name in sorted(paths):
            if name.startswith(".github/ISSUE_TEMPLATE/"):
                with self.subTest(file=name):
                    content = (ROOT / name).read_text(encoding="utf-8")
                    self.assertRegex(content, r"[\u4e00-\u9fff]")
                    self.assertRegex(content, r"[A-Za-z]{4,}")
                    if name.endswith(".yml"):
                        fields = re.findall(r"^ *(?:name|description|value|label): (.+)$", content, re.MULTILINE)
                        self.assertEqual(len(fields), 7)
                        self.assertTrue(all(" / " in field for field in fields))
