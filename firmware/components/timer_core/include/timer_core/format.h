/* Text for the display: elapsed time and deviation (D-01). Plain C, no ESP-IDF headers. */
#pragma once

#include <stddef.h>
#include <stdint.h>

#ifdef __cplusplus
extern "C" {
#endif

/*
 * Elapsed time as "mm:ss" with two-digit minutes below 100 minutes ("00:07", "61:30"), then as
 * many digits as needed ("100:00"). Returns the length written, or -1 if the buffer is too small.
 */
int tc_format_elapsed(char *buf, size_t size, uint32_t seconds);

/*
 * Deviation t - m as "+m:ss" (behind) or "-m:ss" (ahead), "0:00" for zero ("+1:30", "-0:45").
 * Returns the length written, or -1 if the buffer is too small.
 */
int tc_format_deviation(char *buf, size_t size, int32_t deviation_s);

/*
 * Width of the time row when text is drawn one character per cell: colon_w for ':', digit_w for
 * every other character. Counts at most max_cells characters.
 */
int32_t tc_time_row_width(const char *text, int max_cells, int32_t digit_w, int32_t colon_w);

/*
 * Cell widths of one time font: the widest digit, the colon, and the narrower cell of '1' (#15).
 * digit_w and colon_w alone decide the font (tc_time_font_pick), so the font does not change as
 * 1s come and go; one_w only narrows the drawn row (tc_time_layout).
 */
typedef struct {
    int32_t digit_w;
    int32_t colon_w;
    int32_t one_w;
} tc_cell_widths_t;

/*
 * Font for the time row: the index of the first of fonts[0..count), largest first, whose row for
 * text fits room, or the last one if none fits. Counts every digit at digit_w, so the font depends
 * only on the number of digits. The time is never scaled: a scaled row needs an LVGL layer buffer
 * larger than LVGL's memory pool and is then not drawn at all.
 */
int tc_time_font_pick(const char *text, int max_cells, const tc_cell_widths_t *fonts, int count, int32_t room);

/*
 * Cell width of '1' (#15): its ink plus the same room beside the ink as '0' has in a digit cell,
 * so the gap next to a 1 matches the gap between two 0s. At most digit_w, but never narrower than
 * the ink itself (one_ink_w wins over digit_w; the time fonts have one_ink_w far below digit_w).
 */
int32_t tc_one_cell_width(int32_t digit_w, int32_t zero_ink_w, int32_t one_ink_w);

/* Cell width of character c: colon_w for ':', one_w for '1', digit_w for anything else */
int32_t tc_cell_width(char c, const tc_cell_widths_t *widths);

/*
 * Left edge of each cell of the time row in a row room wide; returns the number of cells laid out
 * (at most max_cells), or 0 for NULL arguments (#15).
 *
 * The row is centred on its minute cells (as they are), the colon and every cell after the colon
 * counted at digit_w. The seconds therefore never move the minutes or the colon: the minute
 * digits and the colon move only when the minutes change, the seconds tens digit never moves
 * within a minute, and the seconds units digit moves only when the tens digit turns into or out
 * of a 1 (at :10 and :20).
 */
int tc_time_layout(const char *text, int max_cells, const tc_cell_widths_t *widths, int32_t room, int32_t *cell_x);

/*
 * Where to put a glyph's pen so its ink (ink_w wide, starting ink_ofs_x right of the pen) is
 * centred in the cell starting at cell_x, cell_w wide.
 */
int32_t tc_glyph_x(int32_t cell_x, int32_t cell_w, int32_t ink_w, int32_t ink_ofs_x);

#ifdef __cplusplus
}
#endif
