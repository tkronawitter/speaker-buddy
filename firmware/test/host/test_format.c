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

/* The rounded advance width of code point c in a font file's text; -1 if it cannot be found */
static int32_t glyph_width(const char *text, unsigned c)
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

    /* Glyph id 0 is reserved and comes first, so id n is the n-th .adv_w after it */
    long id = glyph_id_start + offset;
    const char *p = glyphs;
    for (long i = 0; i <= id; i++) {
        p = strstr(p, ".adv_w = ");
        if (p == NULL) {
            return -1;
        }
        p += strlen(".adv_w = ");
    }
    long adv_w = next_number(&p);
    return adv_w < 0 ? -1 : (int32_t)((adv_w + 8) >> 4);
}

/* Narrowest digit of each time font, as read_font finds it: equal to the cell with tabular figures */
static int32_t NARROWEST[3];

static bool read_font(const char *name, tc_cell_widths_t *widths, int32_t *narrowest)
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
    *narrowest = INT32_MAX;
    for (unsigned c = '0'; c <= '9'; c++) {
        int32_t w = glyph_width(text, c);
        if (w < 0) {
            free(text);
            return false;
        }
        if (w > widths->digit_w) {
            widths->digit_w = w;
        }
        if (w < *narrowest) {
            *narrowest = w;
        }
    }
    widths->colon_w = glyph_width(text, ':');
    free(text);
    return widths->colon_w > 0;
}

/* The time fonts of ui.c, largest first: digits_147, digits_120 (from 100:00) and digits_76 (from 1000:00) */
static tc_cell_widths_t FONTS[3];
#define FONT_COUNT 3
#define DIGIT_W (FONTS[0].digit_w)
#define COLON_W (FONTS[0].colon_w)

static bool load_fonts(void)
{
    return read_font("digits_147.c", &FONTS[0], &NARROWEST[0]) && read_font("digits_120.c", &FONTS[1], &NARROWEST[1])
           && read_font("digits_76.c", &FONTS[2], &NARROWEST[2]);
}

/*
 * The widths as the fonts held when the expected row widths below were worked out (147 px: digit
 * 1646 -> 103, ':' 534 -> 33; 120 px: 1344 -> 84, 436 -> 27; 76 px: 851 -> 53, 276 -> 17). A
 * regenerated font that changes them fails here first, with the screen fit checked further down.
 */
static void font_files_give_the_expected_cell_widths(void)
{
    CHECK_EQ_INT(103, FONTS[0].digit_w);
    CHECK_EQ_INT(33, FONTS[0].colon_w);
    CHECK_EQ_INT(84, FONTS[1].digit_w);
    CHECK_EQ_INT(27, FONTS[1].colon_w);
    CHECK_EQ_INT(53, FONTS[2].digit_w);
    CHECK_EQ_INT(17, FONTS[2].colon_w);
}

/*
 * Tabular figures (#15): every digit advance, the 1 too, is as wide as its cell, so no digit sits
 * in a cell made for a wider one. A font generated without tools/tnum-font.py fails here.
 */
static void every_digit_is_as_wide_as_its_cell(void)
{
    for (int i = 0; i < FONT_COUNT; i++) {
        CHECK_EQ_INT(FONTS[i].digit_w, NARROWEST[i]);
    }
}

static void row_width_counts_digit_and_colon_cells(void)
{
    CHECK_EQ_INT(445, tc_time_row_width("88:88", 12, DIGIT_W, COLON_W));
    CHECK_EQ_INT(445, tc_time_row_width("11:11", 12, DIGIT_W, COLON_W));
    CHECK_EQ_INT(548, tc_time_row_width("100:00", 12, DIGIT_W, COLON_W));
    CHECK_EQ_INT(0, tc_time_row_width("", 12, DIGIT_W, COLON_W));
    CHECK_EQ_INT(0, tc_time_row_width(NULL, 12, DIGIT_W, COLON_W));
}

static void row_width_stops_at_the_cell_count(void)
{
    CHECK_EQ_INT(206, tc_time_row_width("100:00", 2, DIGIT_W, COLON_W));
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
    CHECK_EQ_INT(445, width);
}

static void time_from_100_minutes_takes_the_120_px_font(void)
{
    int32_t width;
    CHECK_EQ_INT(1, pick_for(6000, &width));
    CHECK_EQ_INT(447, width);
    CHECK_EQ_INT(1, pick_for(999u * 60u + 59u, &width));
}

static void time_from_1000_minutes_takes_the_76_px_font(void)
{
    int32_t width;
    CHECK_EQ_INT(2, pick_for(1000u * 60u, &width));
    CHECK_EQ_INT(335, width);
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
    RUN(every_digit_is_as_wide_as_its_cell);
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
    return TEST_RESULT();
}
