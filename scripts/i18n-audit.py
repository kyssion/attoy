#!/usr/bin/env python3
"""Audit Attoy localization resources and remaining CJK source literals."""
from __future__ import annotations

import json
import re
import sys
from collections import Counter, defaultdict
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
LOC_DIR = ROOT / "src" / "Attoy.App" / "Resources" / "Localization"
LANGS = ("en", "zh-CN", "zh-TW")
CJK = re.compile(r"[\u3400-\u4dbf\u4e00-\u9fff]")
STRING_WITH_CJK = re.compile(r'(?<!\\)"(?:[^"\\]|\\.)*[\u3400-\u4dbf\u4e00-\u9fff](?:[^"\\]|\\.)*"')
KEY_REFS = [
    re.compile(r'Localization\.(?:TCurrent|FormatCurrent)\(\s*"([^"]+)"'),
    re.compile(r'Localization\.(?:T|Format)\(\s*[^,\n]+,\s*"([^"]+)"'),
]


def iter_sources(root: Path):
    for path in root.rglob("*.cs"):
        parts = set(path.parts)
        if "bin" in parts or "obj" in parts:
            continue
        yield path


def main() -> int:
    resources = {lang: json.loads((LOC_DIR / f"{lang}.json").read_text()) for lang in LANGS}
    keys = {lang: set(data) for lang, data in resources.items()}
    ok = True
    if not (keys["en"] == keys["zh-CN"] == keys["zh-TW"]):
        print("ERROR: localization key sets differ", file=sys.stderr)
        ok = False
    for lang in LANGS:
        for key, value in resources[lang].items():
            if not isinstance(value, str) or not value.strip():
                print(f"ERROR: empty value {lang}:{key}", file=sys.stderr)
                ok = False

    missing = []
    for path in iter_sources(ROOT / "src"):
        text = path.read_text(errors="ignore")
        for pattern in KEY_REFS:
            for match in pattern.finditer(text):
                key = match.group(1)
                if "." not in key or " " in key:
                    continue
                if any(key not in keys[lang] for lang in LANGS):
                    missing.append((key, path.relative_to(ROOT)))
    if missing:
        ok = False
        print(f"ERROR: {len(set(missing))} referenced keys missing in resources", file=sys.stderr)
        for key, path in sorted(set(missing))[:50]:
            print(f"  {key} ({path})", file=sys.stderr)

    totals = Counter()
    unique = defaultdict(set)
    for path in iter_sources(ROOT / "src"):
        if path.name == "PinyinSearch.cs":
            continue
        lines = [line for line in path.read_text(errors="ignore").splitlines() if not line.lstrip().startswith("//")]
        strings = STRING_WITH_CJK.findall("\n".join(lines))
        if not strings:
            continue
        rel = path.relative_to(ROOT / "src")
        project = rel.parts[0]
        totals[project] += len(strings)
        totals["ALL"] += len(strings)
        unique[project].update(strings)
        unique["ALL"].update(strings)

    print(f"languages: {', '.join(LANGS)}; keys: {len(keys['en'])} (parity={'ok' if ok else 'FAIL'})")
    print(f"C# string literals containing CJK (excluding PinyinSearch): {totals['ALL']} occurrences, {len(unique['ALL'])} unique")
    for project in sorted(p for p in totals if p != "ALL" and totals[p]):
        print(f"  {project}: {totals[project]} occurrences, {len(unique[project])} unique")
    by_file = []
    for path in iter_sources(ROOT / "src"):
        if path.name == "PinyinSearch.cs":
            continue
        lines = [line for line in path.read_text(errors="ignore").splitlines() if not line.lstrip().startswith("//")]
        count = len(STRING_WITH_CJK.findall("\n".join(lines)))
        if count:
            by_file.append((count, path.relative_to(ROOT)))
    for count, rel in sorted(by_file, reverse=True)[:20]:
        print(f"  {count:4} {rel}")
    return 0 if ok else 1


if __name__ == "__main__":
    raise SystemExit(main())
