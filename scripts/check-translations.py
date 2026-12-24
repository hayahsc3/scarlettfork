#!/usr/bin/env python3
"""Verify resource references and translated placeholders."""

from collections import Counter
from pathlib import Path
import re
import sys
import xml.etree.ElementTree as ET


ROOT = Path(__file__).resolve().parents[1]
APP = ROOT / "Scarlett"
STRINGS = APP / "Strings"
PLACEHOLDER = re.compile(r"(?<!\{)\{\d+(?:,-?\d+)?(?::[^{}]+)?\}(?!\})")
BUTTON = re.compile(r"\[(?:A|B|X|Y|LB|RB|LT|RT|≡|⧉)\]")  # PadFace.InWords
CODE_REFERENCE = re.compile(r'L10n\.(Get|Marked|Format|FormatMarked)\("([^"]+)"')
XAML_UID = "{http://schemas.microsoft.com/winfx/2006/xaml}Uid"


def read_catalog(path, errors):
    entries = {}
    seen = set()
    for data in ET.parse(path).getroot().findall("data"):
        key = data.get("name")
        value = data.findtext("value")
        if not key or value is None or value == "":
            errors.append(f"{path}: Missing name or value")
        elif key.casefold() in seen:
            errors.append(f"{path}: Duplicate key {key}")
        else:
            entries[key] = value
            seen.add(key.casefold())
    return entries


def main():
    errors = []
    english_file = STRINGS / "en-US" / "Resources.resw"
    english = read_catalog(english_file, errors)
    if not english:
        errors.append("The English resource catalog is empty")
    for path in sorted(STRINGS.glob("*/Resources.resw")):
        if path == english_file:
            continue
        translated = read_catalog(path, errors)
        for key, value in translated.items():
            if key not in english:
                errors.append(f"{path}: Unknown base key {key}")
            elif Counter(PLACEHOLDER.findall(value)) != Counter(PLACEHOLDER.findall(english[key])):
                errors.append(f"{path}: Numbered placeholders changed in {key}")
            elif Counter(BUTTON.findall(value)) != Counter(BUTTON.findall(english[key])):
                errors.append(f"{path}: Marked buttons changed in {key}")
    for path in APP.rglob("*.cs"):
        if {"bin", "obj"}.intersection(path.relative_to(APP).parts):
            continue
        for method, key in CODE_REFERENCE.findall(path.read_text(encoding="utf-8-sig")):
            if key not in english:
                errors.append(f"{path}: Missing resource {key}")
            elif method.startswith("Format") and not PLACEHOLDER.search(english[key]):
                errors.append(f"{path}: Formatted resource has no placeholders: {key}")
    for path in APP.rglob("*.xaml"):
        if {"bin", "obj"}.intersection(path.relative_to(APP).parts):
            continue
        for element in ET.parse(path).iter():
            uid = element.get(XAML_UID)
            if uid and not any(key.startswith(uid + ".") for key in english):
                errors.append(f"{path}: Missing properties for x:Uid {uid}")
    for error in errors:
        print(error, file=sys.stderr)
    if errors:
        return 1
    print(f"Validated {len(english)} English launcher strings and translation references.")
    return 0


if __name__ == "__main__":
    sys.exit(main())
