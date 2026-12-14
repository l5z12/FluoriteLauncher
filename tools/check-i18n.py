# /// script
# requires-python = ">=3.11"
# ///
"""
Verifies localization key and placeholder parity across the app (.resw) and website (i18n JSON) files.

    uv run tools/check-i18n.py
"""
from __future__ import annotations

import json
import re
import sys
import xml.etree.ElementTree as ET
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
STRINGS_DIR = ROOT / "src" / "Fluorite.App" / "Strings"
WEBSITE_I18N_DIR = ROOT / "website" / "src" / "i18n"

RESW_PLACEHOLDER_RE = re.compile(r"\{(\d+)(?:[:,][^}]*)?\}")
WEB_PLACEHOLDER_RE = re.compile(r"\{([a-zA-Z0-9_]+)\}")


def parse_resw(path: Path) -> tuple[dict[str, str], list[str]]:
    tree = ET.parse(path)
    entries: dict[str, str] = {}
    duplicates: list[str] = []
    for elem in tree.getroot().findall("data"):
        name = elem.attrib.get("name", "")
        if not name:
            continue
        if name in entries:
            duplicates.append(name)
        entries[name] = elem.findtext("value") or ""
    return entries, duplicates


def load_json_no_duplicates(path: Path) -> tuple[dict, list[str]]:
    duplicates: list[str] = []

    def hook(pairs: list[tuple[str, object]]) -> dict:
        obj: dict = {}
        for key, value in pairs:
            if key in obj:
                duplicates.append(key)
            obj[key] = value
        return obj

    data = json.loads(path.read_text(encoding="utf-8"), object_pairs_hook=hook)
    if not isinstance(data, dict):
        raise ValueError(f"{path} root must be a JSON object")
    return data, duplicates


def flatten_json(obj: dict, prefix: str = "") -> dict[str, str]:
    flat: dict[str, str] = {}
    for key, value in obj.items():
        full_key = f"{prefix}.{key}" if prefix else key
        if isinstance(value, dict):
            flat.update(flatten_json(value, full_key))
        else:
            flat[full_key] = str(value)
    return flat


def check_resw() -> list[str]:
    errors: list[str] = []
    base_path = STRINGS_DIR / "en-US" / "Resources.resw"
    base_entries, base_dups = parse_resw(base_path)
    for dup in sorted(set(base_dups)):
        errors.append(f"{base_path.relative_to(ROOT)}: duplicate key '{dup}'")

    locale_files = sorted(STRINGS_DIR.glob("*/Resources.resw"))
    if len(locale_files) < 2:
        errors.append(f"{STRINGS_DIR.relative_to(ROOT)}: expected at least 2 locale Resources.resw files")
        return errors

    for path in locale_files:
        if path == base_path:
            continue
        rel = path.relative_to(ROOT)
        entries, dups = parse_resw(path)
        for dup in sorted(set(dups)):
            errors.append(f"{rel}: duplicate key '{dup}'")

        missing = sorted(set(base_entries) - set(entries))
        extra = sorted(set(entries) - set(base_entries))
        for key in missing:
            errors.append(f"{rel}: missing key '{key}'")
        for key in extra:
            errors.append(f"{rel}: extra key '{key}' (not in en-US)")

        for key in sorted(set(base_entries) & set(entries)):
            base_val = base_entries[key]
            val = entries[key]
            if base_val.strip() and not val.strip():
                errors.append(f"{rel}: empty value for '{key}'")
            base_ph = sorted(set(RESW_PLACEHOLDER_RE.findall(base_val)))
            val_ph = sorted(set(RESW_PLACEHOLDER_RE.findall(val)))
            if base_ph != val_ph:
                errors.append(
                    f"{rel}: placeholder mismatch for '{key}' (en-US: {base_ph}, {path.parent.name}: {val_ph})"
                )

    return errors


def check_website_i18n() -> list[str]:
    errors: list[str] = []
    base_path = WEBSITE_I18N_DIR / "en.json"
    base_raw, base_dups = load_json_no_duplicates(base_path)
    for dup in sorted(set(base_dups)):
        errors.append(f"{base_path.relative_to(ROOT)}: duplicate key '{dup}'")
    base_entries = flatten_json(base_raw)

    locale_files = sorted(WEBSITE_I18N_DIR.glob("*.json"))
    if len(locale_files) < 2:
        errors.append(f"{WEBSITE_I18N_DIR.relative_to(ROOT)}: expected at least 2 locale JSON files")
        return errors

    for path in locale_files:
        if path == base_path:
            continue
        rel = path.relative_to(ROOT)
        raw, dups = load_json_no_duplicates(path)
        for dup in sorted(set(dups)):
            errors.append(f"{rel}: duplicate key '{dup}'")
        entries = flatten_json(raw)

        missing = sorted(set(base_entries) - set(entries))
        extra = sorted(set(entries) - set(base_entries))
        for key in missing:
            errors.append(f"{rel}: missing key '{key}'")
        for key in extra:
            errors.append(f"{rel}: extra key '{key}' (not in en.json)")

        for key in sorted(set(base_entries) & set(entries)):
            base_val = base_entries[key]
            val = entries[key]
            if base_val.strip() and not val.strip():
                errors.append(f"{rel}: empty value for '{key}'")
            base_ph = sorted(set(WEB_PLACEHOLDER_RE.findall(base_val)))
            val_ph = sorted(set(WEB_PLACEHOLDER_RE.findall(val)))
            if base_ph != val_ph:
                errors.append(
                    f"{rel}: placeholder mismatch for '{key}' (en.json: {base_ph}, {path.name}: {val_ph})"
                )

    return errors


def main() -> int:
    errors = check_resw() + check_website_i18n()
    if errors:
        for err in errors:
            print(f"::error::{err}" if "GITHUB_ACTIONS" in __import__("os").environ else f"ERROR: {err}")
        print(f"Found {len(errors)} localization issue(s).", file=sys.stderr)
        return 1
    print("Localization parity check passed (app .resw + website i18n JSON).")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
