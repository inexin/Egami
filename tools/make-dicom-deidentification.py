"""Makes Egami.Formats.Extended's DICOM de-identification table from the standard's own XML.

Hub step 2.3.15 (DICOM anonymization). PS3.15, Security and System Management Profiles, is published by NEMA as DocBook XML.
This script reads two of its tables and writes one tab-separated file embedded in the package:

  src/Egami.Formats.Extended/Dicom/DicomDeidentification.txt
    E lines, one per row of table E.1-1 (Application Level Confidentiality Profile Attributes):
      E  Tag  Basic  SafePrivate  UIDs  Device  Institution  Patient  FullDates  ModifiedDates  Descriptors  Structured  Graphics  Name
    Tag is 8 hex digits, group then element, with x where the standard writes one (50xxxxxx is every curve element, 60xx3000
    Overlay Data of every overlay group), or "private" for the row of every private attribute. Basic is the action of the Basic
    Profile (D, Z, X, K, C, U, X/Z, X/D, Z/D, X/Z/D or X/Z/U*); the option columns hold K, C or - where the option does not
    change the action.
    S lines, one per row of table E.3.10-1 (Safe Private Attributes):
      S  Group  Element  VR  PrivateCreator
    Group is 4 hex digits; Element is the 2 hex digits after the block number (the xx of (gggg,xxee)).

The first line names the edition read, such as "# DICOM PS3.15 2026e".

Usage, from the repo root:
  python tools/make-dicom-deidentification.py                      fetches the current part15.xml from dicom.nema.org
  python tools/make-dicom-deidentification.py --xml part15.xml     reads a copy already on disk
"""

import argparse
import os
import re
import sys
import urllib.request
import xml.etree.ElementTree as ET

URL = "https://dicom.nema.org/medical/dicom/current/source/docbook/part15/part15.xml"
NS = {"d": "http://docbook.org/ns/docbook"}
ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
OUT = os.path.join(ROOT, "src", "Egami.Formats.Extended", "Dicom", "DicomDeidentification.txt")
BASIC = {"D", "Z", "X", "K", "C", "U", "X/Z", "X/D", "Z/D", "X/Z/D", "X/Z/U*"}
OPTIONS = 10


def text(cell):
    """Returns a cell's text, whitespace collapsed and zero-width spaces dropped."""
    value = "".join(cell.itertext()).replace("​", "").replace(" ", " ")
    return re.sub(r"\s+", " ", value).strip()


def rows(root, table_id):
    table = root.find(f".//d:table[@{{http://www.w3.org/XML/1998/namespace}}id='{table_id}']", NS)
    if table is None:
        sys.exit(f"{table_id} is missing from the XML")
    for tr in table.findall("d:tbody/d:tr", NS):
        yield [text(td) for td in tr.findall("d:td", NS)]


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--xml", help="a part15.xml already downloaded")
    args = parser.parse_args()
    if args.xml:
        with open(args.xml, "rb") as f:
            data = f.read()
    else:
        with urllib.request.urlopen(URL) as response:
            data = response.read()
    root = ET.fromstring(data)
    edition = text(root.find("d:subtitle", NS)).split(" - ")[0]

    attributes = {}
    for cells in rows(root, "table_E.1-1"):
        if len(cells) != 4 + 1 + OPTIONS:
            sys.exit(f"table E.1-1 row has {len(cells)} cells: {cells}")
        name, tag = cells[0], cells[1]
        if tag.startswith("(gggg,eeee)"):
            tag = "private"
        else:
            match = re.fullmatch(r"\(([0-9A-Fa-fx]{4}),([0-9A-Fa-fx]{4})\)", tag)
            if not match:
                sys.exit(f"table E.1-1 tag not understood: {tag}")
            tag = (match.group(1) + match.group(2)).upper().replace("X", "x")
        basic = cells[4]
        if basic not in BASIC:
            sys.exit(f"table E.1-1 action not understood for {tag}: {basic}")
        options = [value or "-" for value in cells[5:]]
        if any(value not in ("-", "K", "C") for value in options):
            sys.exit(f"table E.1-1 option action not understood for {tag}: {options}")
        if tag in attributes:
            sys.exit(f"table E.1-1 lists {tag} twice")
        attributes[tag] = [basic, *options, re.sub(r" \(see Note \d+\)", "", name)]

    safe = set()
    for cells in rows(root, "table_E.3.10-1"):
        match = re.fullmatch(r"\(([0-9A-Fa-f]{4}),xx([0-9A-Fa-f]{2})\)", cells[0])
        if not match:
            sys.exit(f"table E.3.10-1 tag not understood: {cells[0]}")
        group, element = match.group(1).upper(), match.group(2).upper()
        creator, vr = cells[1], cells[2] or "-"
        if int(group, 16) % 2 == 0:
            sys.exit(f"table E.3.10-1 lists an even group: {cells[0]}")
        safe.add((group, element, vr, creator))

    def sort_key(tag):
        return "~" if tag == "private" else tag.replace("x", "0")

    with open(OUT, "w", encoding="utf-8", newline="\n") as f:
        f.write(f"# {edition}, tables E.1-1 (E Tag Basic SafePrivate UIDs Device Institution Patient FullDates ModifiedDates "
                "Descriptors Structured Graphics Name) and E.3.10-1 (S Group Element VR PrivateCreator)\n")
        for tag in sorted(attributes, key=sort_key):
            f.write("E\t" + tag + "\t" + "\t".join(attributes[tag]) + "\n")
        for row in sorted(safe):
            f.write("S\t" + "\t".join(row) + "\n")
    print(f"{edition}: {len(attributes)} attributes, {len(safe)} safe private attributes")


if __name__ == "__main__":
    main()
