#include "test.h"
#include "timer_core/clock.h"

static void starts_stopped_at_zero(void)
{
    tc_clock_t c;
    tc_clock_init(&c);
    CHECK(!tc_clock_running(&c));
    CHECK_EQ_INT(0, tc_clock_seconds(&c, 5000));
}

static void tap_starts_and_counts(void)
{
    tc_clock_t c;
    tc_clock_init(&c);
    tc_clock_tap(&c, 1000);
    CHECK(tc_clock_running(&c));
    CHECK_EQ_INT(0, tc_clock_seconds(&c, 1999));
    CHECK_EQ_INT(1, tc_clock_seconds(&c, 2000));
    CHECK_EQ_INT(612, tc_clock_seconds(&c, 613000));
}

static void tap_while_running_changes_nothing(void)
{
    tc_clock_t c;
    tc_clock_init(&c);
    tc_clock_tap(&c, 0);
    tc_clock_tap(&c, 5000);
    CHECK(tc_clock_running(&c));
    CHECK_EQ_INT(10, tc_clock_seconds(&c, 10000));
}

static void long_press_pauses_then_resets(void)
{
    tc_clock_t c;
    tc_clock_init(&c);
    tc_clock_tap(&c, 0);
    tc_clock_long_press(&c, 90500);
    CHECK(!tc_clock_running(&c));
    CHECK_EQ_INT(90, tc_clock_seconds(&c, 200000));

    tc_clock_long_press(&c, 210000);
    CHECK(!tc_clock_running(&c));
    CHECK_EQ_INT(0, tc_clock_seconds(&c, 220000));
}

static void tap_after_pause_resumes_from_paused_time(void)
{
    tc_clock_t c;
    tc_clock_init(&c);
    tc_clock_tap(&c, 0);
    tc_clock_long_press(&c, 30000);
    tc_clock_tap(&c, 100000);
    CHECK_EQ_INT(40, tc_clock_seconds(&c, 110000));
}

static void counting_survives_tick_wraparound(void)
{
    tc_clock_t c;
    tc_clock_init(&c);
    tc_clock_tap(&c, UINT32_MAX - 999u);
    CHECK_EQ_INT(5, tc_clock_seconds(&c, 4000u));
}

static void length_survives_reset(void)
{
    tc_clock_t c;
    tc_clock_init(&c);
    tc_clock_set_length(&c, 2700);
    tc_clock_tap(&c, 0);
    tc_clock_long_press(&c, 1000);
    tc_clock_long_press(&c, 2000);
    CHECK_EQ_INT(2700, c.length_s);
}

static void overtime_after_length_online_and_offline(void)
{
    tc_clock_t c;
    tc_clock_init(&c);
    tc_clock_set_length(&c, 2700);
    tc_clock_tap(&c, 0);
    CHECK(!tc_clock_overtime(&c, 2700000, true));
    CHECK(tc_clock_overtime(&c, 2701000, true));
    CHECK(tc_clock_overtime(&c, 2701000, false));
}

static void no_overtime_online_without_length(void)
{
    tc_clock_t c;
    tc_clock_init(&c);
    tc_clock_tap(&c, 0);
    CHECK(!tc_clock_overtime(&c, 4000000, true));
}

static void offline_overtime_from_60_minutes(void)
{
    tc_clock_t c;
    tc_clock_init(&c);
    tc_clock_tap(&c, 0);
    CHECK(!tc_clock_overtime(&c, 3599999, false));
    CHECK(tc_clock_overtime(&c, 3600000, false));
}

static void offline_overtime_from_60_minutes_even_with_longer_length(void)
{
    tc_clock_t c;
    tc_clock_init(&c);
    tc_clock_set_length(&c, 5400);
    tc_clock_tap(&c, 0);
    CHECK(tc_clock_overtime(&c, 3600000, false));
    CHECK(!tc_clock_overtime(&c, 3600000, true));
}

static void blink_is_one_second_on_one_second_off(void)
{
    CHECK(tc_blink_visible(0));
    CHECK(tc_blink_visible(999));
    CHECK(!tc_blink_visible(1000));
    CHECK(!tc_blink_visible(1999));
    CHECK(tc_blink_visible(2000));
}

/* #74: a restored time stands paused and marked; a tap resumes it from there and clears the mark */
static void a_restored_time_waits_paused_and_a_tap_resumes_it(void)
{
    tc_clock_t c;
    tc_clock_init(&c);
    CHECK(!c.restored);
    tc_clock_restore_paused(&c, 2292500, 2700);
    CHECK(c.restored);
    CHECK(!tc_clock_running(&c));
    CHECK_EQ_INT(2292, tc_clock_seconds(&c, 999999));
    CHECK_EQ_INT(2700, c.length_s);

    tc_clock_tap(&c, 1000);
    CHECK(!c.restored);
    CHECK(tc_clock_running(&c));
    CHECK_EQ_INT(2302, tc_clock_seconds(&c, 11000));
}

static void a_long_press_on_a_restored_time_resets_it_and_clears_the_mark(void)
{
    tc_clock_t c;
    tc_clock_init(&c);
    tc_clock_restore_paused(&c, 2292000, 2700);
    tc_clock_long_press(&c, 500);
    CHECK(!c.restored);
    CHECK(!tc_clock_running(&c));
    CHECK_EQ_INT(0, tc_clock_seconds(&c, 500));
    CHECK_EQ_INT(2700, c.length_s);
}

/* #72: a never-used clock obeys the laptop's start line once */
static void a_fresh_clock_starts_from_zero_on_the_laptop_line(void)
{
    tc_clock_t c;
    tc_clock_init(&c);
    CHECK(c.fresh);
    CHECK(tc_clock_auto_armed(&c));
    CHECK(tc_clock_laptop_start(&c, 1000));
    CHECK(tc_clock_running(&c));
    CHECK(!c.fresh);
    CHECK(c.auto_hint);
    CHECK(!tc_clock_auto_armed(&c));
    CHECK_EQ_INT(1, c.touches); /* counts as a touch, so persist writes again after "ended" */
    CHECK_EQ_INT(0, tc_clock_seconds(&c, 1000));
    CHECK_EQ_INT(5, tc_clock_seconds(&c, 6000));

    /* A second start is ignored: time, touches and hint stay */
    CHECK(!tc_clock_laptop_start(&c, 4000));
    CHECK_EQ_INT(5, tc_clock_seconds(&c, 6000));
    CHECK_EQ_INT(1, c.touches);
    CHECK(c.auto_hint);
}

static void a_start_after_a_tap_or_a_pause_is_ignored(void)
{
    tc_clock_t c;
    tc_clock_init(&c);
    tc_clock_tap(&c, 0);
    CHECK(!c.fresh);
    CHECK(!tc_clock_auto_armed(&c));
    CHECK(!tc_clock_laptop_start(&c, 3000));
    CHECK_EQ_INT(1, c.touches);
    CHECK(!c.auto_hint);

    tc_clock_long_press(&c, 4000); /* paused at 4 s */
    CHECK(!c.fresh);
    CHECK(!tc_clock_laptop_start(&c, 5000));
    CHECK(!tc_clock_running(&c));
    CHECK_EQ_INT(4, tc_clock_seconds(&c, 9000));

    /* Paused at 0 s, started and stopped within the same second: used, not fresh */
    tc_clock_init(&c);
    tc_clock_tap(&c, 0);
    tc_clock_long_press(&c, 0);
    CHECK(!tc_clock_running(&c));
    CHECK_EQ_INT(0, tc_clock_elapsed_ms(&c, 0));
    CHECK(!tc_clock_auto_armed(&c));
}

static void a_start_on_a_restored_time_is_ignored(void)
{
    tc_clock_t c;
    tc_clock_init(&c);
    tc_clock_restore_paused(&c, 2292000, 2700);
    CHECK(!c.fresh);
    CHECK(!tc_clock_auto_armed(&c));
    CHECK(!tc_clock_laptop_start(&c, 100));
    CHECK(!tc_clock_running(&c));
    CHECK(c.restored);
    CHECK_EQ_INT(2292, tc_clock_seconds(&c, 100));

    /* A restored 00:00 is never started by the laptop either */
    tc_clock_init(&c);
    tc_clock_restore_paused(&c, 0, 0);
    CHECK(!tc_clock_auto_armed(&c));
}

/* User decision 1: a long-press reset to 00:00 re-arms the laptop start */
static void a_long_press_reset_re_arms_the_laptop_start(void)
{
    tc_clock_t c;
    tc_clock_init(&c);
    tc_clock_tap(&c, 0);
    tc_clock_long_press(&c, 5000); /* pause */
    CHECK(!tc_clock_auto_armed(&c));
    tc_clock_long_press(&c, 6000); /* reset */
    CHECK(c.fresh);
    CHECK(tc_clock_auto_armed(&c));
    CHECK(tc_clock_laptop_start(&c, 7000));
    CHECK_EQ_INT(3, tc_clock_seconds(&c, 10000));

    /* A long press on a restored time resets it as well */
    tc_clock_init(&c);
    tc_clock_restore_paused(&c, 2292000, 2700);
    tc_clock_long_press(&c, 100);
    CHECK(tc_clock_auto_armed(&c));
    CHECK_EQ_INT(2700, c.length_s);
}

/* User decision 1: the 3-minute drop of a restored time re-arms too, and keeps L and touches */
static void the_restore_drop_re_arms_and_keeps_length_and_touches(void)
{
    tc_clock_t c;
    tc_clock_init(&c);
    tc_clock_tap(&c, 0);
    tc_clock_restore_paused(&c, 2292000, 2700);
    tc_clock_drop_restored(&c);
    CHECK(!c.restored);
    CHECK(!tc_clock_running(&c));
    CHECK_EQ_INT(0, tc_clock_seconds(&c, 999999));
    CHECK_EQ_INT(2700, c.length_s);
    CHECK_EQ_INT(1, c.touches);
    CHECK(c.fresh);
    CHECK(tc_clock_auto_armed(&c));
    CHECK(tc_clock_laptop_start(&c, 200000));
    CHECK_EQ_INT(2, c.touches);
}

/* Decision 3: the hint flag stays until a touch; a touch on the running clock clears it */
static void a_touch_clears_the_auto_start_hint(void)
{
    tc_clock_t c;
    tc_clock_init(&c);
    tc_clock_laptop_start(&c, 0);
    tc_clock_tap(&c, 9000000); /* no effect on the running time */
    CHECK(!c.auto_hint);
    CHECK(tc_clock_running(&c));
    CHECK_EQ_INT(9000, tc_clock_seconds(&c, 9000000));
    CHECK(!tc_clock_auto_armed(&c));

    tc_clock_init(&c);
    tc_clock_laptop_start(&c, 0);
    tc_clock_long_press(&c, 3000); /* pause */
    CHECK(!c.auto_hint);
    CHECK(!c.fresh);
}

/* #138: every timer_core function ignores NULL arguments */
static void null_arguments_are_ignored(void)
{
    tc_clock_init(NULL);
    tc_clock_tap(NULL, 0);
    tc_clock_long_press(NULL, 0);
    tc_clock_drop_restored(NULL);
    tc_clock_restore_paused(NULL, 1000, 60);
    tc_clock_set_length(NULL, 60);
    CHECK(!tc_clock_auto_armed(NULL));
    CHECK(!tc_clock_laptop_start(NULL, 0));
    CHECK(!tc_clock_running(NULL));
    CHECK_EQ_INT(0, tc_clock_seconds(NULL, 5000));
    CHECK_EQ_INT(0, tc_clock_elapsed_ms(NULL, 5000));
    CHECK(!tc_clock_overtime(NULL, 5000, false));
}

int main(void)
{
    RUN(null_arguments_are_ignored);
    RUN(starts_stopped_at_zero);
    RUN(tap_starts_and_counts);
    RUN(tap_while_running_changes_nothing);
    RUN(long_press_pauses_then_resets);
    RUN(tap_after_pause_resumes_from_paused_time);
    RUN(counting_survives_tick_wraparound);
    RUN(length_survives_reset);
    RUN(overtime_after_length_online_and_offline);
    RUN(no_overtime_online_without_length);
    RUN(offline_overtime_from_60_minutes);
    RUN(offline_overtime_from_60_minutes_even_with_longer_length);
    RUN(blink_is_one_second_on_one_second_off);
    RUN(a_restored_time_waits_paused_and_a_tap_resumes_it);
    RUN(a_long_press_on_a_restored_time_resets_it_and_clears_the_mark);
    RUN(a_fresh_clock_starts_from_zero_on_the_laptop_line);
    RUN(a_start_after_a_tap_or_a_pause_is_ignored);
    RUN(a_start_on_a_restored_time_is_ignored);
    RUN(a_long_press_reset_re_arms_the_laptop_start);
    RUN(the_restore_drop_re_arms_and_keeps_length_and_touches);
    RUN(a_touch_clears_the_auto_start_hint);
    return TEST_RESULT();
}
