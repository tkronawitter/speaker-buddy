"""Writes a copy of a font whose digits 0-9 are its tabular figures (#15).

The time is drawn in fixed cells, one per digit. With the default (proportional) figures of
Montserrat the narrow 1 leaves a visibly wider gap in such a cell; its tabular figures (the .tf
glyphs behind the OpenType feature tnum) are all equally wide, and the tabular 1 has far wider ink
(447 of 700 units against 257 of 370 for the default 1), so it leaves much less of its cell empty. lv_font_conv picks glyphs by code point and cannot apply OpenType features, so this
points the digit code points at the tabular glyphs in every Unicode cmap subtable.

Needs Python 3 with fontTools (pip install fonttools). Called by tools/make-time-fonts.ps1.
Usage: python tools/tnum-font.py IN.ttf OUT.ttf
"""
import sys

from fontTools.ttLib import TTFont

NAMES = ['zero', 'one', 'two', 'three', 'four', 'five', 'six', 'seven', 'eight', 'nine']


def main():
    if len(sys.argv) != 3:
        sys.exit(__doc__)
    font = TTFont(sys.argv[1])
    order = set(font.getGlyphOrder())
    missing = [name + '.tf' for name in NAMES if name + '.tf' not in order]
    if missing:
        sys.exit('the font has no tabular figures: ' + ', '.join(missing) + ' missing')
    for table in font['cmap'].tables:
        if table.isUnicode():
            for i, name in enumerate(NAMES):
                if ord('0') + i in table.cmap:
                    table.cmap[ord('0') + i] = name + '.tf'
    font.save(sys.argv[2])


if __name__ == '__main__':
    main()
