"""Instances Egami's variable subsets with fontTools' instancer and compares them with Egami's own static instances.

tests/Egami.Fonts.Tests/VariableSubsetTests.cs writes each variable subset (SubsetOptions.KeepVariations) and its static instances
to .cache/font-subsets, and a .positions file per font to .cache/variable-subsets: one line per position with the variable file,
the instance file and the axis values. For each line this loads the variable subset, instances it at the position with
fontTools.varLib.instancer and checks that every glyph's outline (glyf points or components), advance and side bearing, and the
OS/2, hhea and post values MVAR varies, equal the instance Egami wrote. Any difference is printed and the exit code is 1.

Usage (from the repo root, after the Egami.Fonts tests ran):
  docker run --rm -v "$PWD:/w" egami-fontref:2.7.2 python /w/tools/fontref/check_variable_subsets.py /w
"""
import glob
import io
import os
import sys

from fontTools.ttLib import TTFont
from fontTools.varLib import instancer

ROOT = sys.argv[1] if len(sys.argv) > 1 else "/w"
SUBSETS = os.path.join(ROOT, ".cache/font-subsets")
OS2 = ["sTypoAscender", "sTypoDescender", "sTypoLineGap", "usWinAscent", "usWinDescent", "sxHeight", "sCapHeight",
       "ySubscriptYSize", "ySuperscriptYOffset", "yStrikeoutSize", "yStrikeoutPosition"]
HHEA = ["ascent", "descent", "lineGap", "caretSlopeRise", "caretSlopeRun", "caretOffset"]
POST = ["underlinePosition", "underlineThickness"]


def glyph_data(font, name):
    glyph = font["glyf"][name]
    if glyph.isComposite():
        return ("composite", [(font.getGlyphID(c.glyphName), c.x, c.y, c.flags & ~0x0200) for c in glyph.components])
    if glyph.numberOfContours == 0:
        return ("empty",)
    coords, ends, _ = glyph.getCoordinates(font["glyf"])
    return ("simple", list(coords), list(ends))


def compare(variable_path, instance_path, location):
    problems = []
    font = TTFont(variable_path)
    if "avar" in font and font["avar"].majorVersion >= 2:
        return None
    # Every axis pinned, as Egami's instance is, and saved and read back, so the points are rounded as a font holds them.
    full = {a.axisTag: a.defaultValue for a in font["fvar"].axes}
    full.update(location)
    data = io.BytesIO()
    instancer.instantiateVariableFont(font, full, inplace=False).save(data)
    data.seek(0)
    varied = TTFont(data)
    egami = TTFont(instance_path)
    order = varied.getGlyphOrder()
    if len(order) != len(egami.getGlyphOrder()):
        return [f"{len(order)} glyphs, Egami's instance has {len(egami.getGlyphOrder())}"]
    egami_order = egami.getGlyphOrder()
    for gid, name in enumerate(order):
        a, b = glyph_data(varied, name), glyph_data(egami, egami_order[gid])
        if a != b:
            problems.append(f"glyph {gid} ({name}) outline differs")
        if varied["hmtx"][name] != egami["hmtx"][egami_order[gid]]:
            problems.append(f"glyph {gid} ({name}) metrics {varied['hmtx'][name]}, Egami {egami['hmtx'][egami_order[gid]]}")
    for table, fields in (("OS/2", OS2), ("hhea", HHEA), ("post", POST)):
        for field in fields:
            x, y = getattr(varied[table], field), getattr(egami[table], field)
            if x != y:
                problems.append(f"{table}.{field} {x}, Egami {y}")
    return problems


failed = checked = skipped = 0
for positions in sorted(glob.glob(os.path.join(ROOT, ".cache/variable-subsets/*.positions"))):
    for line in open(positions, encoding="utf-8").read().splitlines():
        variable, instance, values = line.split("\t")
        location = {}
        for item in filter(None, values.split(",")):
            tag, value = item.split("=")
            location[tag] = float(value)
        try:
            problems = compare(os.path.join(SUBSETS, variable), os.path.join(SUBSETS, instance), location)
        except Exception as e:
            problems = [f"{type(e).__name__}: {e}"]
        if problems is None:
            skipped += 1
            print(f"skip {instance}: avar 2, which fontTools 4.55's instancer does not apply")
            continue
        checked += 1
        if problems:
            failed += 1
            print(f"FAIL {instance} at {values or 'default'}: " + "; ".join(problems[:8]))
        else:
            print(f"ok   {instance} at {values or 'default'}")
print(f"{checked - failed} of {checked} instances equal fontTools' instancer ({skipped} skipped)")
sys.exit(1 if failed else 0)
