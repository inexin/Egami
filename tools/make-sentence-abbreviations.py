"""Generates Egami.Fonts' built-in sentence break suppressions (src/Egami.Fonts/Unicode/SentenceAbbreviations.eabbr) from CLDR.

The source is CLDR's common/segments/<language>.xml at a pinned release, each file checked against its SHA-256 and cached in
.cache/cldr/<tag>/segments. Every <suppressions type="standard"> list of the SentenceBreak segmentation is kept: the
abbreviations after which a full stop does not end a sentence ("Mr.", "z. B."). CLDR data is under the Unicode License v3; the
notice is in THIRD-PARTY-NOTICES.md ("CLDR sentence break suppressions").

The output is a Deflate stream of UTF-8 text: per language a line "@<language>", then one entry per line in CLDR's order. The
output depends only on the CLDR files, so running the tool twice gives the same bytes.

Never edit the .eabbr file by hand; rerun this tool.

Usage, from the repo root:
  python tools/make-sentence-abbreviations.py
"""
import hashlib
import os
import sys
import urllib.request
import xml.etree.ElementTree as ET
import zlib

TAG = "release-49"
COMMIT = "96e54b273d2da4ec6fbad350ba19ff23fa24a588"  # the commit TAG names
URL = f"https://raw.githubusercontent.com/unicode-org/cldr/{COMMIT}/common/segments/"
CACHE = f".cache/cldr/{TAG}/segments"
OUT = "src/Egami.Fonts/Unicode/SentenceAbbreviations.eabbr"

# The CLDR files with a standard suppression list (the other files in common/segments, such as ja, zh and root, have none).
FILES = {
    "de": "40f4e46d6d8c9092c647bba7a51ca49f49cb4af355e6fd20b32b39a5fbeb1e91",
    "en": "28fcec4dba18d36ca328bfc3aeb123aab7247d626974c3e6b00c31386af9a5f9",
    "es": "93530ae88b84586d39ae85df43551bbe2591cde1c43e00b865b85bccdad9ee85",
    "fr": "4338c5d32f0ba108bef5807c7109d0a50cfff0b31365eaac635b2998fedf25e3",
    "it": "a078175e5beef4b56edd122d3f86eaca4dbca404f85e03f45e6e3a5444073883",
    "pt": "25f5bd35421925cc956a3986afc99e813b5f61f21cd368c76d99bb46be413765",
    "ru": "1b1066fdb8428fd8d77e0ebe78443248cf5d7f0551e4b3004f663191ecd7977a",
}


def fetch(language):
    path = os.path.join(CACHE, language + ".xml")
    if not os.path.exists(path):
        os.makedirs(CACHE, exist_ok=True)
        print(f"Downloading {URL}{language}.xml")
        with urllib.request.urlopen(URL + language + ".xml") as response:
            data = response.read()
        with open(path, "wb") as f:
            f.write(data)
    with open(path, "rb") as f:
        data = f.read()
    digest = hashlib.sha256(data).hexdigest()
    if digest != FILES[language]:
        sys.exit(f"{path}: SHA-256 {digest} does not match the pinned {FILES[language]}; delete it and run again.")
    return data


lines = []
for language in sorted(FILES):
    root = ET.fromstring(fetch(language))
    entries = []
    for segmentation in root.iter("segmentation"):
        if segmentation.get("type") != "SentenceBreak":
            continue
        for suppressions in segmentation.iter("suppressions"):
            if suppressions.get("type") == "standard":
                entries.extend(s.text.strip() for s in suppressions.iter("suppression") if s.text and s.text.strip())
    if not entries:
        sys.exit(f"{language}.xml has no standard sentence break suppressions.")
    seen = set()
    unique = [e for e in entries if not (e in seen or seen.add(e))]
    for e in unique:
        assert "\n" not in e and not e.startswith("@"), e
    lines.append("@" + language)
    lines.extend(unique)
    print(f"{language}: {len(unique)} entries")

text = ("\n".join(lines) + "\n").encode("utf-8")
packed = zlib.compressobj(9, zlib.DEFLATED, -15)
data = packed.compress(text) + packed.flush()
with open(OUT, "wb") as f:
    f.write(data)
print(f"{OUT}: {len(text)} bytes of text, {len(data)} packed.")
