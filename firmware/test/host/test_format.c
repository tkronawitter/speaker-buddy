#include <stdbool.h>
#include <stdint.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>

#include "test.h"
#include "timer_core/format.h"

static void elapsed_is_mm_ss(void)
{
    char buf[16];
    CHECK_EQ_INT(5, tc_format_elapsed(buf, sizeof buf, 0));
    CHECK_EQ_STR("00:00", buf);
    tc_format_elapsed(buf, sizeof buf, 7);
    CHECK_EQ_STR("00:07", buf);
    tc_format_elapsed(buf, sizeof buf, 612);
    CHECK_EQ_STR("10:12", buf);
    tc_format_elapsed(buf, sizeof buf, 3690);
    CHECK_EQ_STR("61:30", buf);
    tc_format_elapsed(buf, sizeof buf, 5999);
    CHECK_EQ_STR("99:59", buf);
}

static void elapsed_beyond_99_minutes_grows(void)
{
    char buf[16];
    CHECK_EQ_INT(6, tc_format_elapsed(buf, sizeof buf, 6000));
    CHECK_EQ_STR("100:00", buf);
}

static void elapsed_reports_a_too_small_buffer(void)
{
    char buf[5];
    CHECK_EQ_INT(-1, tc_format_elapsed(buf, sizeof buf, 612));
    CHECK_EQ_INT(-1, tc_format_elapsed(NULL, 0, 612));
}

static void deviation_has_sign_and_m_ss(void)
{
    char buf[16];
    tc_format_deviation(buf, sizeof buf, 90);
    CHECK_EQ_STR("+1:30", buf);
    tc_format_deviation(buf, sizeof buf, -45);
    CHECK_EQ_STR("-0:45", buf);
    tc_format_deviation(buf, sizeof buf, 0);
    CHECK_EQ_STR("0:00", buf);
    tc_format_deviation(buf, sizeof buf, 600);
    CHECK_EQ_STR("+10:00", buf);
}

static void deviation_handles_int32_min(void)
{
    char buf[32];
    CHECK(tc_format_deviation(buf, sizeof buf, INT32_MIN) > 0);
    CHECK_EQ_STR("-35791394:08", buf);
}

static void deviation_reports_a_too_small_buffer(void)
{
    char buf[4];
    CHECK_EQ_INT(-1, tc_format_deviation(buf, sizeof buf, 90));
}

/*
 * Cell widths of the time fonts, read from the generated font files (main/fonts/digits_*.c) the
 * way ui.c gets them from LVGL: the widest digit and ':', adv_w in 1/16 px rounded as LVGL rounds
 * it, (adv_w + 8) >> 4 (#138). A regenerated font changes the widths here too, so the screen fit
 * below is checked against the fonts the firmware really draws. The screen is 448 px wide.
 */
#define SCREEN_W 448
#define FONT_FILE_MAX 400000

/* Reads the next unsigned number after the text at *pos; -1 if there is none */
static long next_number(const char **pos)
{
    const char *p = *pos;
    while (*p != '\0' && (*p < '0' || *p > '9')) {
        p++;
    }
    if (*p == '\0') {
        return -1;
    }
    long value = 0;
    while (*p >= '0' && *p <= '9') {
        value = value * 10 + (*p - '0');
        p++;
    }
    *pos = p;
    return value;
}

/* Field (".adv_w = ", ".box_w = ") of code point c's glyph in a font file's text; -1 if it cannot be found */
static long glyph_field(const char *text, unsigned c, const char *field)
{
    /* One full cmap (format 0, the --range of the font's Opts line) is all the parser knows */
    if (strstr(text, ".cmap_num = 1,") == NULL || strstr(text, "LV_FONT_FMT_TXT_CMAP_FORMAT0_FULL") == NULL) {
        return -1;
    }
    const char *start = strstr(text, ".range_start = ");
    const char *length = strstr(text, ".range_length = ");
    const char *first = strstr(text, ".glyph_id_start = ");
    const char *offsets = strstr(text, "glyph_id_ofs_list_0[] = {");
    const char *glyphs = strstr(text, "glyph_dsc[] = {");
    if (start == NULL || length == NULL || first == NULL || offsets == NULL || glyphs == NULL) {
        return -1;
    }
    long range_start = next_number(&start);
    long range_length = next_number(&length);
    long glyph_id_start = next_number(&first);
    if (range_start < 0 || range_length < 0 || glyph_id_start < 0 || (long)c < range_start
        || (long)c - range_start >= range_length) {
        return -1;
    }

    /* Skip the "0" of the array name, then the offset of c within the range */
    offsets = strchr(offsets, '{');
    long offset = -1;
    for (long i = 0; i <= (long)c - range_start; i++) {
        offset = next_number(&offsets);
    }
    if (offset < 0) {
        return -1;
    }

    /* Glyph id 0 is reserved and comes first, so id n is the n-th field after it */
    long id = glyph_id_start + offset;
    const char *p = glyphs;
    for (long i = 0; i <= id; i++) {
        p = strstr(p, field);
        if (p == NULL) {
            return -1;
        }
        p += strlen(field);
    }
    /* .ofs_x may be negative; a negative result also reads as "not found" (-1) to the callers */
    bool negative = *p == '-';
    long value = next_number(&p);
    return negative && value > 0 ? -value : value;
}

/* The rounded advance width of code point c in a font file's text; -1 if it cannot be found */
static int32_t glyph_width(const char *text, unsigned c)
{
    long adv_w = glyph_field(text, c, ".adv_w = ");
    return adv_w < 0 ? -1 : (int32_t)((adv_w + 8) >> 4);
}

static bool read_font(const char *name, tc_cell_widths_t *widths)
{
    char path[512];
    snprintf(path, sizeof path, "%s/%s", FONT_DIR, name);
    FILE *file = fopen(path, "rb");
    if (file == NULL) {
        return false;
    }
    char *text = malloc(FONT_FILE_MAX + 1);
    size_t len = text == NULL ? 0 : fread(text, 1, FONT_FILE_MAX, file);
    fclose(file);
    if (text == NULL || len == 0 || len == FONT_FILE_MAX) {
        free(text);
        return false;
    }
    text[len] = '\0';

    widths->digit_w = 0;
    for (unsigned c = '0'; c <= '9'; c++) {
        int32_t w = glyph_width(text, c);
        if (w < 0) {
            free(text);
            return false;
        }
        if (w > widths->digit_w) {
            widths->digit_w = w;
        }
    }
    widths->colon_w = glyph_width(text, ':');
    /* As ui.c computes it from LVGL's glyph descriptors (box_w is the ink width in px) */
    long zero_ink = glyph_field(text, '0', ".box_w = ");
    long one_ink = glyph_field(text, '1', ".box_w = ");
    free(text);
    if (zero_ink <= 0 || one_ink <= 0) {
        return false;
    }
    widths->one_w = tc_one_cell_width(widths->digit_w, (int32_t)zero_ink, (int32_t)one_ink);
    return widths->colon_w > 0;
}

/*
 * True if every glyph of the time ('0'..'9', ':') has its ink inside its advance and no wider than
 * a digit cell: ui.c sizes each label to its advance and the label clips its text there, and
 * tc_glyph_x needs the ink to fit the cell. A regenerated font that breaks this fails here.
 */
static bool ink_fits(const char *name, int32_t digit_w)
{
    char path[512];
    snprintf(path, sizeof path, "%s/%s", FONT_DIR, name);
    FILE *file = fopen(path, "rb");
    if (file == NULL) {
        return false;
    }
    char *text = malloc(FONT_FILE_MAX + 1);
    size_t len = text == NULL ? 0 : fread(text, 1, FONT_FILE_MAX, file);
    fclose(file);
    if (text == NULL || len == 0 || len == FONT_FILE_MAX) {
        free(text);
        return false;
    }
    text[len] = '\0';
    bool fits = true;
    for (unsigned c = '0'; c <= ':'; c++) {
        long box_w = glyph_field(text, c, ".box_w = ");
        long ofs_x = glyph_field(text, c, ".ofs_x = ");
        int32_t advance = glyph_width(text, c);
        fits = fits && box_w > 0 && ofs_x >= 0 && ofs_x + box_w <= advance && box_w <= digit_w;
    }
    free(text);
    return fits;
}

/* The time fonts of ui.c, largest first: digits_150, digits_120 (from 100:00) and digits_76 (from 1000:00) */
static tc_cell_widths_t FONTS[3];
#define FONT_COUNT 3
#define DIGIT_W (FONTS[0].digit_w)
#define COLON_W (FONTS[0].colon_w)

static bool load_fonts(void)
{
    return read_font("digits_150.c", &FONTS[0]) && read_font("digits_120.c", &FONTS[1])
           && read_font("digits_76.c", &FONTS[2]);
}

/*
 * The widths as the fonts held when the expected row widths below were worked out (150 px: "4"
 * 1606 -> 100, ':' 545 -> 34; 120 px: 1284 -> 80, 436 -> 27; 76 px: 814 -> 51, 276 -> 17). A
 * regenerated font that changes them fails here first, with the screen fit checked further down.
 */
static void font_files_give_the_expected_cell_widths(void)
{
    CHECK_EQ_INT(100, FONTS[0].digit_w);
    CHECK_EQ_INT(34, FONTS[0].colon_w);
    CHECK_EQ_INT(80, FONTS[1].digit_w);
    CHECK_EQ_INT(27, FONTS[1].colon_w);
    CHECK_EQ_INT(51, FONTS[2].digit_w);
    CHECK_EQ_INT(17, FONTS[2].colon_w);
    /* The 1 cell is narrower than a digit cell, so the row is never wider than the font pick assumed */
    CHECK(FONTS[0].one_w < FONTS[0].digit_w);
    CHECK(FONTS[1].one_w < FONTS[1].digit_w);
    CHECK(FONTS[2].one_w < FONTS[2].digit_w);
    CHECK(ink_fits("digits_150.c", FONTS[0].digit_w));
    CHECK(ink_fits("digits_120.c", FONTS[1].digit_w));
    CHECK(ink_fits("digits_76.c", FONTS[2].digit_w));
}

static void row_width_counts_digit_and_colon_cells(void)
{
    CHECK_EQ_INT(434, tc_time_row_width("88:88", 12, DIGIT_W, COLON_W));
    CHECK_EQ_INT(434, tc_time_row_width("11:11", 12, DIGIT_W, COLON_W));
    CHECK_EQ_INT(534, tc_time_row_width("100:00", 12, DIGIT_W, COLON_W));
    CHECK_EQ_INT(0, tc_time_row_width("", 12, DIGIT_W, COLON_W));
    CHECK_EQ_INT(0, tc_time_row_width(NULL, 12, DIGIT_W, COLON_W));
}

static void row_width_stops_at_the_cell_count(void)
{
    CHECK_EQ_INT(200, tc_time_row_width("100:00", 2, DIGIT_W, COLON_W));
}

static int pick_for(uint32_t seconds, int32_t *width)
{
    char buf[16];
    tc_format_elapsed(buf, sizeof buf, seconds);
    int font = tc_time_font_pick(buf, 12, FONTS, FONT_COUNT, SCREEN_W);
    *width = tc_time_row_width(buf, 12, FONTS[font].digit_w, FONTS[font].colon_w);
    return font;
}

static void time_below_100_minutes_keeps_the_large_font(void)
{
    int32_t width;
    CHECK_EQ_INT(0, pick_for(0, &width));
    CHECK_EQ_INT(0, pick_for(5999, &width));
    CHECK_EQ_INT(434, width);
}

static void time_from_100_minutes_takes_the_120_px_font(void)
{
    int32_t width;
    CHECK_EQ_INT(1, pick_for(6000, &width));
    CHECK_EQ_INT(427, width);
    CHECK_EQ_INT(1, pick_for(999u * 60u + 59u, &width));
}

static void time_from_1000_minutes_takes_the_76_px_font(void)
{
    int32_t width;
    CHECK_EQ_INT(2, pick_for(1000u * 60u, &width));
    CHECK_EQ_INT(323, width);
}

static void every_reachable_time_fits_the_screen(void)
{
    /* The clock counts milliseconds in a uint32_t, so t never exceeds UINT32_MAX / 1000 s (71582:47) */
    int32_t width;
    for (uint32_t seconds = 0; seconds < 1001u * 60u; seconds += 7u) {
        pick_for(seconds, &width);
        CHECK(width <= SCREEN_W);
    }
    pick_for(UINT32_MAX / 1000u, &width);
    CHECK(width <= SCREEN_W);
}

/*
 * The 1 cell (#15): '1' ink plus the room '0' has beside its ink (150 px: 39 + 100 - 86; 120 px:
 * 32 + 80 - 70; 76 px: 21 + 51 - 45), so the gap next to a 1 matches the gap between two 0s.
 */
static void one_cell_gives_a_1_the_room_of_a_0(void)
{
    CHECK_EQ_INT(53, FONTS[0].one_w);
    CHECK_EQ_INT(42, FONTS[1].one_w);
    CHECK_EQ_INT(27, FONTS[2].one_w);
    CHECK_EQ_INT(54, tc_one_cell_width(100, 86, 40));
    /* Never wider than a digit cell, never narrower than the ink */
    CHECK_EQ_INT(100, tc_one_cell_width(100, 10, 39));
    CHECK_EQ_INT(120, tc_one_cell_width(100, 100, 120));
}

static void cell_width_per_character(void)
{
    CHECK_EQ_INT(100, tc_cell_width('0', &FONTS[0]));
    CHECK_EQ_INT(100, tc_cell_width('8', &FONTS[0]));
    CHECK_EQ_INT(53, tc_cell_width('1', &FONTS[0]));
    CHECK_EQ_INT(34, tc_cell_width(':', &FONTS[0]));
    CHECK_EQ_INT(0, tc_cell_width('0', NULL));
}

/* Lays out the time for seconds in the font ui.c picks; returns the cell count */
static int layout_for(uint32_t seconds, char *buf, size_t size, int *font, int32_t *cell_x)
{
    tc_format_elapsed(buf, size, seconds);
    *font = tc_time_font_pick(buf, 12, FONTS, FONT_COUNT, SCREEN_W);
    return tc_time_layout(buf, 12, &FONTS[*font], SCREEN_W, cell_x);
}

static void layout_of_the_board_check_times(void)
{
    char buf[16];
    int font;
    int32_t x[12];

    /* No 1: the cells as before #15, 434 px centred (the glyphs inside now centred by ink, not advance) */
    CHECK_EQ_INT(5, layout_for(59u * 60u + 59u, buf, sizeof buf, &font, x));
    CHECK_EQ_INT(0, font);
    CHECK_EQ_INT(7, x[0]);
    CHECK_EQ_INT(107, x[1]);
    CHECK_EQ_INT(207, x[2]);
    CHECK_EQ_INT(241, x[3]);
    CHECK_EQ_INT(341, x[4]);

    /* "11:11": minutes 2 x 53, centred on 106 + 34 + 2 x 100 */
    layout_for(11u * 60u + 11u, buf, sizeof buf, &font, x);
    CHECK_EQ_INT(54, x[0]);
    CHECK_EQ_INT(107, x[1]);
    CHECK_EQ_INT(160, x[2]);
    CHECK_EQ_INT(194, x[3]);
    CHECK_EQ_INT(247, x[4]);

    /* "100:00" at 120 px: 42 + 80 + 80 + 27 + 2 x 80 = 389 */
    CHECK_EQ_INT(6, layout_for(6000, buf, sizeof buf, &font, x));
    CHECK_EQ_INT(1, font);
    CHECK_EQ_INT(29, x[0]);
    CHECK_EQ_INT(71, x[1]);
    CHECK_EQ_INT(151, x[2]);
    CHECK_EQ_INT(231, x[3]);
    CHECK_EQ_INT(258, x[4]);
    CHECK_EQ_INT(338, x[5]);

    /* "101:11": 42 + 80 + 42 + 27 + 2 x 80 = 351 */
    layout_for(101u * 60u + 11u, buf, sizeof buf, &font, x);
    CHECK_EQ_INT(48, x[0]);
    CHECK_EQ_INT(90, x[1]);
    CHECK_EQ_INT(170, x[2]);
    CHECK_EQ_INT(212, x[3]);
    CHECK_EQ_INT(239, x[4]);
    CHECK_EQ_INT(281, x[5]);
}

static void layout_rejects_null(void)
{
    int32_t x[12];
    CHECK_EQ_INT(0, tc_time_layout(NULL, 12, &FONTS[0], SCREEN_W, x));
    CHECK_EQ_INT(0, tc_time_layout("00:00", 12, NULL, SCREEN_W, x));
    CHECK_EQ_INT(0, tc_time_layout("00:00", 12, &FONTS[0], SCREEN_W, NULL));
    CHECK_EQ_INT(2, tc_time_layout("00:00", 2, &FONTS[0], SCREEN_W, x));
}

static void glyph_ink_is_centred_in_its_cell(void)
{
    /* 150 px '1': ink 39 wide, 1 px right of the pen, in a 53 px cell at 54: ink at 61..100 */
    CHECK_EQ_INT(60, tc_glyph_x(54, 53, 39, 1));
    /* '0': ink 86 wide, 7 px right of the pen, in a 100 px cell at 7: pen at 7, ink at 14..100 */
    CHECK_EQ_INT(7, tc_glyph_x(7, 100, 86, 7));
}

static bool row_fits(const char *text, int count, const tc_cell_widths_t *widths, const int32_t *x)
{
    return count > 0 && x[0] >= 0 && x[count - 1] + tc_cell_width(text[count - 1], widths) <= SCREEN_W;
}

/*
 * Every second up to 1001 minutes, step 1 s: the row stays on the screen, and within a minute the
 * minute digits, the colon and the seconds tens digit never move; the seconds units digit moves
 * only when the tens digit changes (#15).
 */
static void layout_moves_only_what_the_rule_allows(void)
{
    char buf[16];
    char prev_buf[16] = "";
    int font;
    int prev_font = -1;
    int32_t x[12];
    int32_t prev_x[12];
    int prev_count = 0;
    bool fits = true;
    bool still = true;

    for (uint32_t seconds = 0; seconds < 1001u * 60u; seconds++) {
        int count = layout_for(seconds, buf, sizeof buf, &font, x);
        fits = fits && row_fits(buf, count, &FONTS[font], x);
        if (seconds % 60u != 0 && count == prev_count && font == prev_font) {
            int units = count - 1;
            for (int i = 0; i < units; i++) {
                still = still && x[i] == prev_x[i];
            }
            /* The units cell may move only when the tens digit turns into or out of a 1 (:10, :20) */
            bool tens_one_changed = (buf[units - 1] == '1') != (prev_buf[units - 1] == '1');
            if (!tens_one_changed) {
                still = still && x[units] == prev_x[units];
            }
        } else if (seconds % 60u != 0) {
            still = false;
        }
        memcpy(prev_x, x, sizeof x);
        memcpy(prev_buf, buf, sizeof buf);
        prev_count = count;
        prev_font = font;
    }
    CHECK(fits);
    CHECK(still);

    /*
     * Beyond the sweep: the widest rows of 4 and 5 minute digits have no 1 ("2000:00",
     * "59999:59"), and the last reachable time. Any other row is narrower, as a 1 cell is
     * narrower than a digit cell.
     */
    static const uint32_t far[] = {2000u * 60u, 9999u * 60u + 59u, 59999u * 60u + 59u, UINT32_MAX / 1000u};
    for (size_t i = 0; i < sizeof far / sizeof far[0]; i++) {
        int count = layout_for(far[i], buf, sizeof buf, &font, x);
        CHECK(row_fits(buf, count, &FONTS[font], x));
    }
}

static void pick_falls_back_to_the_last_font(void)
{
    CHECK_EQ_INT(2, tc_time_font_pick("71582788:15", 12, FONTS, FONT_COUNT, SCREEN_W));
    CHECK_EQ_INT(0, tc_time_font_pick("00:00", 12, FONTS, 1, 10));
    CHECK_EQ_INT(0, tc_time_font_pick("00:00", 12, NULL, 0, SCREEN_W));
}

int main(void)
{
    if (!load_fonts()) {
        fprintf(stderr, "font files in %s not readable or not in the expected LVGL layout\n", FONT_DIR);
        return 1;
    }
    RUN(font_files_give_the_expected_cell_widths);
    RUN(elapsed_is_mm_ss);
    RUN(elapsed_beyond_99_minutes_grows);
    RUN(elapsed_reports_a_too_small_buffer);
    RUN(deviation_has_sign_and_m_ss);
    RUN(deviation_handles_int32_min);
    RUN(deviation_reports_a_too_small_buffer);
    RUN(row_width_counts_digit_and_colon_cells);
    RUN(row_width_stops_at_the_cell_count);
    RUN(time_below_100_minutes_keeps_the_large_font);
    RUN(time_from_100_minutes_takes_the_120_px_font);
    RUN(time_from_1000_minutes_takes_the_76_px_font);
    RUN(every_reachable_time_fits_the_screen);
    RUN(pick_falls_back_to_the_last_font);
    RUN(one_cell_gives_a_1_the_room_of_a_0);
    RUN(cell_width_per_character);
    RUN(layout_of_the_board_check_times);
    RUN(layout_rejects_null);
    RUN(glyph_ink_is_centred_in_its_cell);
    RUN(layout_moves_only_what_the_rule_allows);
    return TEST_RESULT();
}
