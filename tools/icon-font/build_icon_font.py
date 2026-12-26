r"""Builds People/Assets/Fonts/PeopleIcons.ttf from Microsoft's Fluent UI System Icons fonts (MIT).

Only the glyphs listed in icons.txt go in, under the code points listed there, so the app ships a few
kilobytes instead of two 3 MB fonts. fontTools is needed only to run this, never by the app.

    py -m venv %TEMP%\icon-font-venv
    %TEMP%\icon-font-venv\Scripts\python -m pip install fonttools
    %TEMP%\icon-font-venv\Scripts\python -I tools\icon-font\build_icon_font.py

Without --fonts it fetches FluentSystemIcons-Filled.ttf and -Regular.ttf at the pinned commit into a
temporary folder and deletes them after. With --fonts DIR it reads them from DIR. The output is the same
for the same inputs: the font's dates are fixed.
"""

import argparse
import pathlib
import sys
import tempfile
import urllib.request

from fontTools.fontBuilder import FontBuilder
from fontTools.pens.recordingPen import DecomposingRecordingPen
from fontTools.pens.ttGlyphPen import TTGlyphPen
from fontTools.ttLib import TTFont

# The upstream commit the glyphs come from (2026-12-14). Change it only on purpose, then rebuild and
# look at every icon in Light, Dark and a contrast theme.
UPSTREAM_COMMIT = "acc9fdaa5aa29883ff9acf9b5c944c18d2eb7331"
UPSTREAM = "https://raw.githubusercontent.com/microsoft/fluentui-system-icons/{commit}/fonts/{name}"
STYLES = ("Filled", "Regular")
FAMILY = "People Icons"
# 2026-12-24 00:00 UTC, as seconds since 1904 (the font's own epoch), so a rebuild gives the same bytes.
FIXED_DATE = 3_881_260_800

HERE = pathlib.Path(__file__).resolve().parent
OUTPUT = HERE.parent.parent / "People" / "Assets" / "Fonts" / "PeopleIcons.ttf"


def read_list(path):
    icons = []
    for line in path.read_text(encoding="utf-8").splitlines():
        line = line.strip()
        if not line or line.startswith("#"):
            continue
        code, glyph, constant = line.split()
        style = "Filled" if glyph.endswith("_filled") else "Regular"
        icons.append((int(code, 16), glyph, constant, style))
    codes = [code for code, *_ in icons]
    if len(set(codes)) != len(codes):
        sys.exit("icons.txt: a code point is listed twice")
    if any(not 0xE000 <= code <= 0xF8FF for code in codes):
        sys.exit("icons.txt: code points must be in the private use area U+E000 to U+F8FF")
    return icons


def fetch(folder):
    for style in STYLES:
        name = f"FluentSystemIcons-{style}.ttf"
        url = UPSTREAM.format(commit=UPSTREAM_COMMIT, name=name)
        print(f"fetching {name} at {UPSTREAM_COMMIT[:12]}")
        with urllib.request.urlopen(url) as response, open(folder / name, "wb") as out:
            out.write(response.read())


def build(fonts_dir, icons):
    sources = {style: TTFont(fonts_dir / f"FluentSystemIcons-{style}.ttf") for style in STYLES}
    first = sources["Filled"]
    units = first["head"].unitsPerEm
    for style, font in sources.items():
        if font["head"].unitsPerEm != units:
            sys.exit(f"{style}: a different em size; the glyphs would not match")

    order = [".notdef"]
    cmap = {}
    glyphs = {}
    advances = {".notdef": (units, 0)}
    glyphs[".notdef"] = TTGlyphPen(None).glyph()
    for code, upstream, _constant, style in icons:
        font = sources[style]
        # The upstream glyph names are the icons' names; the code point upstream is not ours.
        glyph = upstream
        if glyph not in font.getGlyphOrder():
            sys.exit(f"{upstream} is not in FluentSystemIcons-{style}.ttf at {UPSTREAM_COMMIT[:12]}")
        recording = DecomposingRecordingPen(font.getGlyphSet())
        font.getGlyphSet()[glyph].draw(recording)
        pen = TTGlyphPen(None)
        recording.replay(pen)
        name = f"u{code:04X}"
        order.append(name)
        outline = pen.glyph()
        outline.recalcBounds(None)
        glyphs[name] = outline
        cmap[code] = name
        # The outline keeps its coordinates and the upstream advance. Its left side bearing is its own left
        # edge, as TrueType expects: the copied side bearing was 0, which made Windows draw every icon from
        # its left edge, about 2 epx left of centre at 20 px (C5 retest 3, the missed call card).
        # PeopleIconsTests checks it.
        advances[name] = (font["hmtx"][glyph][0], outline.xMin)

    builder = FontBuilder(units, isTTF=True)
    builder.setupGlyphOrder(order)
    builder.setupCharacterMap(cmap)
    builder.setupGlyf(glyphs)
    builder.setupHorizontalMetrics(advances)
    hhea = first["hhea"]
    builder.setupHorizontalHeader(ascent=hhea.ascent, descent=hhea.descent)
    os2 = first["OS/2"]
    builder.setupOS2(
        sTypoAscender=os2.sTypoAscender, sTypoDescender=os2.sTypoDescender, sTypoLineGap=os2.sTypoLineGap,
        usWinAscent=os2.usWinAscent, usWinDescent=os2.usWinDescent,
    )
    builder.setupNameTable({
        "copyright": "Copyright (c) 2020 Microsoft Corporation",
        "familyName": FAMILY,
        "styleName": "Regular",
        "uniqueFontIdentifier": f"{FAMILY} {UPSTREAM_COMMIT[:12]}",
        "fullName": FAMILY,
        "psName": "PeopleIcons",
        "version": f"Version 1.000; Fluent UI System Icons {UPSTREAM_COMMIT[:12]}",
        "licenseDescription": "MIT License. A subset of Fluent UI System Icons by Microsoft.",
        "licenseInfoURL": "https://github.com/microsoft/fluentui-system-icons/blob/main/LICENSE",
    })
    builder.setupPost()
    font = builder.font
    font["head"].created = FIXED_DATE
    font["head"].modified = FIXED_DATE
    font.recalcTimestamp = False
    return font


def main():
    parser = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    parser.add_argument("--fonts", type=pathlib.Path, help="a folder with FluentSystemIcons-Filled.ttf and -Regular.ttf")
    parser.add_argument("--output", type=pathlib.Path, default=OUTPUT)
    args = parser.parse_args()
    icons = read_list(HERE / "icons.txt")
    if args.fonts:
        font = build(args.fonts, icons)
    else:
        with tempfile.TemporaryDirectory() as folder:
            folder = pathlib.Path(folder)
            fetch(folder)
            font = build(folder, icons)
    args.output.parent.mkdir(parents=True, exist_ok=True)
    font.save(args.output)
    print(f"{args.output.name}: {len(icons)} icons, {args.output.stat().st_size} bytes")


if __name__ == "__main__":
    main()
