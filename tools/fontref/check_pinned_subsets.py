"""Compares Egami's pinned variable subsets with fontTools' instancer, and their sizes with the instancer and pyftsubset.

tests/Egami.Fonts.Tests/PinnedSubsetTests.cs writes each subset with pinned axes (SubsetOptions.KeepVariations with Variations) and
the variable subset of the same glyphs to .cache/font-subsets, and a .pins file per font to .cache/pinned-subsets: one line per pin
set with the pinned file, the variable file, the pins, the kept glyphs' ids in the full font and the full font. For each line this
pins the variable subset with fontTools.varLib.instancer (a partial instance) and checks that Egami's pinned subset has the same
axes, named instances and STAT axis values, and draws and measures every glyph as the instancer's does at the default and each
end of every axis left, and at two inner points (each point and advance within 1.5 units: each side rounds its new default and
its scaled deltas). A CFF2 subset's outlines are checked against the variable subset's own drawing at the pins and the
position instead, as the instancer rounds each blended operand. Then it prints the sizes of Egami's pinned subset, of the instancer's partial instance of the variable subset,
and of the full font pinned by the instancer and cut to the same glyphs by pyftsubset, with the variation tables' own sizes.
Any difference is printed and the exit code is 1.

Usage (from the repo root, after the Egami.Fonts tests ran):
  docker run --rm -v "$PWD:/w" egami-fontref:2.7.2 python /w/tools/fontref/check_pinned_subsets.py /w
"""
import glob
import io
import os
import sys

from fontTools import subset
from fontTools.pens.recordingPen import RecordingPen
from fontTools.ttLib import TTFont
from fontTools.varLib import instancer

ROOT = sys.argv[1] if len(sys.argv) > 1 else "/w"
SUBSETS = os.path.join(ROOT, ".cache/font-subsets")
TOLERANCE = 1.5 + 1e-3
TABLES = ["glyf", "gvar", "CFF2", "HVAR", "MVAR", "GDEF", "GSUB", "GPOS", "fvar", "avar", "STAT", "cvar"]


def saved(font):
    data = io.BytesIO()
    font.save(data)
    data.seek(0)
    return TTFont(data), len(data.getvalue())


def drawn(glyphs, name):
    pen = RecordingPen()
    glyphs[name].draw(pen)
    # A closed contour's final lineTo back to its start is optional: fontTools' CFF2 drawing may or may not write it.
    return [(op, args) for op, args in pen.value if op != "closePath" and op != "endPath"]


def worst(a, b):
    if len(a) != len(b):
        return None
    w = 0
    for (op_a, pa), (op_b, pb) in zip(a, b):
        if op_a != op_b or len(pa) != len(pb):
            return None
        for (xa, ya), (xb, yb) in zip(pa, pb):
            w = max(w, abs(xa - xb), abs(ya - yb))
    return w


def positions(font):
    axes = font["fvar"].axes
    yield {}
    for a in axes:
        yield {a.axisTag: a.minValue}
        yield {a.axisTag: a.maxValue}
    yield {a.axisTag: a.minValue + (a.defaultValue - a.minValue) * 0.37 for a in axes}
    yield {a.axisTag: a.defaultValue + (a.maxValue - a.defaultValue) * 0.61 for a in axes}


def stat_values(font):
    if "STAT" not in font or font["STAT"].table.AxisValueArray is None:
        return 0
    return len(font["STAT"].table.AxisValueArray.AxisValue)


def sizes(font):
    return {t: len(font.getTableData(t)) for t in TABLES if t in font}


def compare(pinned_path, variable_path, pins):
    problems = []
    egami = TTFont(pinned_path)
    tools, tools_size = saved(instancer.instantiateVariableFont(TTFont(variable_path), dict(pins), inplace=False))
    axes = [a.axisTag for a in egami["fvar"].axes]
    if axes != [a.axisTag for a in tools["fvar"].axes]:
        return [f"axes {axes}, fontTools {[a.axisTag for a in tools['fvar'].axes]}"], tools_size, tools
    if len(egami["fvar"].instances) != len(tools["fvar"].instances):
        problems.append(f"{len(egami['fvar'].instances)} named instances, fontTools {len(tools['fvar'].instances)}")
    if stat_values(egami) != stat_values(tools):
        problems.append(f"{stat_values(egami)} STAT axis values, fontTools {stat_values(tools)}")
    order = egami.getGlyphOrder()
    if len(order) != len(tools.getGlyphOrder()):
        return problems + [f"{len(order)} glyphs, fontTools {len(tools.getGlyphOrder())}"], tools_size, tools
    names = tools.getGlyphOrder()
    cff = "CFF2" in egami
    full = TTFont(variable_path)
    for location in positions(egami):
        mine, theirs = egami.getGlyphSet(location=location), tools.getGlyphSet(location=location)
        # A CFF2 outline is checked against the variable subset's own drawing at the pins and the position: the instancer rounds
        # each blended operand, so its error adds up along a contour, while Egami rounds where each point lies.
        exact = full.getGlyphSet(location={**dict(pins), **location}) if cff else None
        for gid, name in enumerate(order):
            where = f"glyph {gid} at {location or 'default'}"
            w = worst(drawn(mine, name), drawn(exact, names[gid]) if cff else drawn(theirs, names[gid]))
            if cff:
                CFF_WORST[1] = max(CFF_WORST[1], worst(drawn(theirs, names[gid]), drawn(exact, names[gid])) or 0)
            if w is None:
                problems.append(f"{where}: outline has other segments")
            elif w > TOLERANCE:
                problems.append(f"{where}: outline off by {w:g}")
            elif cff:
                CFF_WORST[0] = max(CFF_WORST[0], w)
            if abs(mine[name].width - theirs[names[gid]].width) > TOLERANCE:
                problems.append(f"{where}: advance {mine[name].width:g}, fontTools {theirs[names[gid]].width:g}")
    return problems, tools_size, tools


def pyftsubset(original, pins, gids):
    font, _ = saved(instancer.instantiateVariableFont(TTFont(original), dict(pins), inplace=False))
    options = subset.Options()
    options.notdef_outline = True
    options.name_IDs = ["*"]
    options.name_languages = ["*"]
    subsetter = subset.Subsetter(options)
    subsetter.populate(gids=gids)
    subsetter.subset(font)
    return saved(font)


failed = checked = 0
CFF_WORST = [0, 0]
totals = [0, 0, 0]
for listing in sorted(glob.glob(os.path.join(ROOT, ".cache/pinned-subsets/*.pins"))):
    for line in open(listing, encoding="utf-8").read().splitlines():
        pinned, variable, values, gids, original = line.split("\t")
        pins = [(item.split("=")[0], float(item.split("=")[1])) for item in filter(None, values.split(","))]
        pinned_path = os.path.join(SUBSETS, pinned)
        try:
            problems, tools_size, tools = compare(pinned_path, os.path.join(SUBSETS, variable), pins)
            cut, cut_size = pyftsubset(os.path.join(ROOT, original), pins, [int(g) for g in gids.split(",")])
        except Exception as e:
            if os.environ.get("TRACE"):
                import traceback
                traceback.print_exc()
            problems, tools_size, tools, cut, cut_size = [f"{type(e).__name__}: {e}"], 0, None, None, 0
        checked += 1
        size = os.path.getsize(pinned_path)
        totals = [totals[0] + size, totals[1] + tools_size, totals[2] + cut_size]
        mine = sizes(TTFont(pinned_path))
        theirs = sizes(cut) if cut is not None else {}
        tables = " ".join(f"{t} {mine.get(t, 0)}/{theirs.get(t, 0)}" for t in TABLES if t in mine or t in theirs)
        print(f"{'FAIL' if problems else 'ok  '} {pinned} at {values}: {size} bytes, instancer {tools_size}, instancer+pyftsubset {cut_size}; {tables}")
        if problems:
            failed += 1
            print("     " + "; ".join(problems[:8]))
print(f"CFF2 outlines off the exact drawing by {CFF_WORST[0]:g} at most, fontTools' instancer's by {CFF_WORST[1]:g}")
print(f"{checked - failed} of {checked} pinned subsets match fontTools' instancer; "
      f"sizes {totals[0]} bytes, instancer {totals[1]}, instancer+pyftsubset {totals[2]}")
sys.exit(1 if failed else 0)
