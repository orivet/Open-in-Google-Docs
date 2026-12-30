"""Builds the embedded fonts in fonts/ from the variable Inter font. Run from the repository root.

    python tools/fonts.py "Inter[opsz,wght].ttf"

https://github.com/google/fonts/tree/main/ofl/inter
"""
import sys
from fontTools import subset
from fontTools.ttLib import TTFont
from fontTools.varLib.instancer import instantiateVariableFont

CHARACTERS = [*range(0x20, 0x17F), *range(0x400, 0x4FF), 0x2013, 0x2014, 0x2018, 0x2019, 0x201C, 0x201D, 0x201E,
              0x2022, 0x2026, 0x2116, 0x20AC, 0x2190, 0x2192, 0x2212]

for weight, name in ((500, "Medium"), (600, "SemiBold"), (700, "Bold")):
    font = TTFont(sys.argv[1])
    instantiateVariableFont(font, {"wght": weight, "opsz": 18}, inplace=True)
    options = subset.Options(name_IDs=["*"], layout_features=["kern", "ccmp", "locl", "mark"], hinting=False)
    subsetter = subset.Subsetter(options)
    subsetter.populate(unicodes=CHARACTERS)
    subsetter.subset(font)

    # A plain family per weight. Windows would rename the family after STAT.
    del font["STAT"]
    names = font["name"]
    names.names = [n for n in names.names if n.nameID < 256 and n.nameID not in (16, 17, 21, 22, 25)]
    family = "OGD Inter " + name
    for name_id, value in ((1, family), (2, "Regular"), (3, family), (4, family), (6, family.replace(" ", ""))):
        names.setName(value, name_id, 3, 1, 0x409)
        names.setName(value, name_id, 1, 0, 0)
    os2, hhea = font["OS/2"], font["hhea"]
    os2.usWeightClass, os2.fsSelection, font["head"].macStyle = 400, os2.fsSelection & ~0x21 | 0x40, 0

    # One ascent everywhere: GDI+ reports one of these and draws with another, and text ends up off centre.
    os2.usWinAscent = os2.sTypoAscender = hhea.ascent
    os2.usWinDescent, os2.sTypoDescender = -hhea.descent, hhea.descent
    os2.sTypoLineGap = hhea.lineGap = 0
    font.save(f"fonts/{name}.ttf")
