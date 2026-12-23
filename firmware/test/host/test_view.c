#include "test.h"
#include "timer_core/view.h"

static const tc_link_state_t offline = { false, 0, false, 0 };

static void offline_is_neutral_with_disconnected_symbol(void)
{
    tc_clock_t c;
    tc_view_t v;
    tc_clock_init(&c);
    tc_clock_tap(&c, 0);
    tc_view_compose(&c, 612000, &offline, &v);
    CHECK_EQ_INT(612, v.seconds);
    CHECK_EQ_INT(TC_COLOR_BLACK, v.background);
    CHECK_EQ_INT(TC_COLOR_WHITE, v.foreground);
    CHECK(!v.show_deviation);
    CHECK(v.show_disconnected);
}

static void online_shows_laptop_colour_and_deviation(void)
{
    tc_clock_t c;
    tc_view_t v;
    tc_link_state_t link = { true, 0x00A000, true, 90 };
    tc_clock_init(&c);
    tc_view_compose(&c, 0, &link, &v);
    CHECK_EQ_INT(0x00A000, v.background);
    CHECK_EQ_INT(TC_COLOR_WHITE, v.foreground);
    CHECK(v.show_deviation);
    CHECK_EQ_INT(90, v.deviation_s);
    CHECK(!v.show_disconnected);
}

static void online_null_deviation_hides_the_line(void)
{
    tc_clock_t c;
    tc_view_t v;
    tc_link_state_t link = { true, 0x000000, false, 77 };
    tc_clock_init(&c);
    tc_view_compose(&c, 0, &link, &v);
    CHECK(!v.show_deviation);
    CHECK_EQ_INT(0, v.deviation_s);
}

static void light_background_gets_black_digits(void)
{
    CHECK_EQ_INT(TC_COLOR_BLACK, tc_contrast_color(0xFFFFFF));
    CHECK_EQ_INT(TC_COLOR_BLACK, tc_contrast_color(0xFFFF00));
    CHECK_EQ_INT(TC_COLOR_WHITE, tc_contrast_color(0x000000));
    CHECK_EQ_INT(TC_COLOR_WHITE, tc_contrast_color(0x00A000));
    CHECK_EQ_INT(TC_COLOR_WHITE, tc_contrast_color(0xC00000));
    CHECK_EQ_INT(TC_COLOR_WHITE, tc_contrast_color(0x8000A0));
}

static void overtime_online_blinks_orange_with_black_digits(void)
{
    tc_clock_t c;
    tc_view_t v;
    tc_link_state_t link = { true, 0x8000A0, true, 120 };
    tc_clock_init(&c);
    tc_clock_set_length(&c, 2700);
    tc_clock_tap(&c, 0);

    tc_view_compose(&c, 2702000, &link, &v);
    CHECK_EQ_INT(TC_COLOR_OVERTIME, v.background);
    CHECK_EQ_INT(TC_COLOR_BLACK, v.foreground);
    CHECK(v.show_deviation);

    tc_view_compose(&c, 2703000, &link, &v);
    CHECK_EQ_INT(TC_COLOR_BLACK, v.background);
    CHECK_EQ_INT(TC_COLOR_OVERTIME, v.foreground);
}

static void overtime_offline_from_60_minutes_keeps_the_symbol(void)
{
    tc_clock_t c;
    tc_view_t v;
    tc_clock_init(&c);
    tc_clock_tap(&c, 0);

    tc_view_compose(&c, 3598000, &offline, &v);
    CHECK_EQ_INT(TC_COLOR_BLACK, v.background);
    CHECK_EQ_INT(TC_COLOR_WHITE, v.foreground);

    tc_view_compose(&c, 3600000, &offline, &v);
    CHECK_EQ_INT(TC_COLOR_OVERTIME, v.background);
    CHECK(v.show_disconnected);
}

static void link_colour_is_masked_to_24_bits(void)
{
    tc_clock_t c;
    tc_view_t v;
    tc_link_state_t link = { true, 0xFF00A000u, false, 0 };
    tc_clock_init(&c);
    tc_view_compose(&c, 0, &link, &v);
    CHECK_EQ_INT(0x00A000, v.background);
}

/* #74: the restored mark shows online and offline until a tap or long press clears it */
static void a_restored_clock_shows_the_mark_until_touched(void)
{
    tc_clock_t c;
    tc_view_t v;
    tc_link_state_t link = { true, 0x000000, false, 0 };
    tc_clock_init(&c);
    tc_view_compose(&c, 0, &offline, &v);
    CHECK(!v.show_restored);

    tc_clock_restore_paused(&c, 2292000, 2700);
    tc_view_compose(&c, 0, &offline, &v);
    CHECK(v.show_restored);
    CHECK_EQ_INT(2292, v.seconds);
    tc_view_compose(&c, 0, &link, &v);
    CHECK(v.show_restored);

    tc_clock_tap(&c, 100);
    tc_view_compose(&c, 100, &link, &v);
    CHECK(!v.show_restored);
}

/* #72, #205: the hint shows after a laptop start until the first touch, at most for 5 minutes */
static void the_auto_start_hint_goes_at_a_touch(void)
{
    tc_clock_t c;
    tc_view_t v;
    tc_link_state_t link = { true, 0x00A000, false, 0 };
    tc_clock_init(&c);
    tc_view_compose(&c, 0, &link, &v);
    CHECK(!v.show_auto_start);

    tc_clock_laptop_start(&c, 1000);
    tc_view_compose(&c, 1000, &link, &v);
    CHECK(v.show_auto_start);
    CHECK(!v.show_restored);
    tc_view_compose(&c, 200000, &offline, &v);
    CHECK(v.show_auto_start);

    /* Before the limit a tap removes it at once */
    tc_clock_tap(&c, 200000);
    tc_view_compose(&c, 200000, &link, &v);
    CHECK(!v.show_auto_start);

    /* A long press clears it as well */
    tc_clock_init(&c);
    tc_clock_laptop_start(&c, 0);
    tc_clock_long_press(&c, 1000);
    tc_view_compose(&c, 1000, &link, &v);
    CHECK(!v.show_auto_start);

    /* No hint for a start by tap */
    tc_clock_init(&c);
    tc_clock_tap(&c, 0);
    tc_view_compose(&c, 0, &link, &v);
    CHECK(!v.show_auto_start);
}

/* #205: gone when the clock reads 05:00, and it does not come back in the same talk */
static void the_auto_start_hint_goes_after_5_minutes(void)
{
    tc_clock_t c;
    tc_view_t v;
    tc_link_state_t link = { true, 0x00A000, false, 0 };
    /* The start is just before the tick wraps, so the limit is checked across the wrap too */
    const uint32_t start = UINT32_MAX - 1000u;
    tc_clock_init(&c);
    tc_clock_laptop_start(&c, start);
    tc_view_compose(&c, start + 299999u, &link, &v);
    CHECK_EQ_INT(299, v.seconds);
    CHECK(v.show_auto_start);
    tc_view_compose(&c, start + 299999u, &offline, &v);
    CHECK(v.show_auto_start);

    tc_view_compose(&c, start + 300000u, &link, &v);
    CHECK_EQ_INT(300, v.seconds);
    CHECK(!v.show_auto_start);
    tc_view_compose(&c, start + 300000u, &offline, &v);
    CHECK(!v.show_auto_start);
    CHECK(tc_clock_running(&c));

    /* Not after hours, a pause or a resume either */
    tc_view_compose(&c, start + 3u * 3600000u, &link, &v);
    CHECK(!v.show_auto_start);
    tc_clock_long_press(&c, start + 3u * 3600000u);
    tc_view_compose(&c, start + 3u * 3600000u, &link, &v);
    CHECK(!v.show_auto_start);
    tc_clock_tap(&c, start + 4u * 3600000u);
    tc_view_compose(&c, start + 4u * 3600000u, &link, &v);
    CHECK(!v.show_auto_start);
}

/* The hint and the "restored" mark share their place and never show together */
static void the_auto_start_hint_and_the_restored_mark_never_show_together(void)
{
    tc_clock_t c;
    tc_view_t v;
    tc_clock_init(&c);
    tc_clock_laptop_start(&c, 0);
    tc_clock_restore_paused(&c, 60000, 0);
    tc_view_compose(&c, 0, &offline, &v);
    CHECK(v.show_restored);
    CHECK(!v.show_auto_start);

    /* Even a clock with both flags set shows only the mark */
    c.auto_hint = true;
    tc_view_compose(&c, 0, &offline, &v);
    CHECK(v.show_restored);
    CHECK(!v.show_auto_start);
}

/* #138: every timer_core function ignores NULL arguments */
static void null_arguments_are_ignored(void)
{
    tc_clock_t c;
    tc_link_state_t link = {.online = true, .color = 0x00FF00u};
    tc_view_t view = {.seconds = 7};
    tc_clock_init(&c);
    tc_view_compose(NULL, 0, &link, &view);
    tc_view_compose(&c, 0, NULL, &view);
    tc_view_compose(&c, 0, &link, NULL);
    CHECK_EQ_INT(7, view.seconds);
}

int main(void)
{
    RUN(null_arguments_are_ignored);
    RUN(offline_is_neutral_with_disconnected_symbol);
    RUN(online_shows_laptop_colour_and_deviation);
    RUN(online_null_deviation_hides_the_line);
    RUN(light_background_gets_black_digits);
    RUN(overtime_online_blinks_orange_with_black_digits);
    RUN(overtime_offline_from_60_minutes_keeps_the_symbol);
    RUN(link_colour_is_masked_to_24_bits);
    RUN(a_restored_clock_shows_the_mark_until_touched);
    RUN(the_auto_start_hint_goes_at_a_touch);
    RUN(the_auto_start_hint_goes_after_5_minutes);
    RUN(the_auto_start_hint_and_the_restored_mark_never_show_together);
    return TEST_RESULT();
}
