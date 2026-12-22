#include "test.h"
#include "timer_core/session.h"

static tc_line_t state_line(uint32_t color, bool has_deviation, int32_t deviation_s)
{
    tc_line_t l = { 0 };
    l.type = TC_LINE_STATE;
    l.color = color;
    l.has_deviation = has_deviation;
    l.deviation_s = deviation_s;
    return l;
}

static void offline_until_the_first_line(void)
{
    tc_session_t s;
    tc_session_init(&s);
    CHECK(!tc_session_online(&s, 0));
    CHECK(!tc_session_online(&s, 100000));
}

static void state_line_sets_colour_and_deviation_and_goes_online(void)
{
    tc_session_t s;
    tc_clock_t c;
    tc_link_state_t link;
    tc_session_init(&s);
    tc_clock_init(&c);
    tc_line_t l = state_line(0x00A000, true, 90);
    tc_session_apply(&s, &l, &c, 5000);
    tc_session_link_state(&s, 5000, &link);
    CHECK(link.online);
    CHECK_EQ_INT(0x00A000, link.color);
    CHECK(link.has_deviation);
    CHECK_EQ_INT(90, link.deviation_s);
}

static void link_is_lost_after_three_seconds_without_a_line(void)
{
    tc_session_t s;
    tc_clock_t c;
    tc_session_init(&s);
    tc_clock_init(&c);
    tc_line_t l = state_line(0x00A000, false, 0);
    tc_session_apply(&s, &l, &c, 10000);
    CHECK(tc_session_online(&s, 12999));
    CHECK(!tc_session_online(&s, 13000));
    tc_session_apply(&s, &l, &c, 14000);
    CHECK(tc_session_online(&s, 14000));
}

static void online_check_survives_tick_wraparound(void)
{
    tc_session_t s;
    tc_clock_t c;
    tc_session_init(&s);
    tc_clock_init(&c);
    tc_line_t l = state_line(0, false, 0);
    tc_session_apply(&s, &l, &c, UINT32_MAX - 500u);
    CHECK(tc_session_online(&s, 1000u));
    CHECK(!tc_session_online(&s, 2600u));
}

static void length_line_sets_the_clock_length(void)
{
    tc_session_t s;
    tc_clock_t c;
    tc_session_init(&s);
    tc_clock_init(&c);
    tc_line_t l = { 0 };
    l.type = TC_LINE_LENGTH;
    l.length_s = 2700;
    tc_session_apply(&s, &l, &c, 0);
    CHECK_EQ_INT(2700, c.length_s);
    CHECK(tc_session_online(&s, 0));
}

static void null_length_clears_the_length_and_its_overtime(void)
{
    tc_session_t s;
    tc_clock_t c;
    tc_session_init(&s);
    tc_clock_init(&c);
    tc_line_t l = { 0 };
    l.type = TC_LINE_LENGTH;
    l.length_s = 60;
    tc_session_apply(&s, &l, &c, 0);
    tc_clock_tap(&c, 0);
    CHECK(tc_clock_overtime(&c, 61000u, true));

    l.length_s = 0; /* {"v":1,"L":null} */
    tc_session_apply(&s, &l, &c, 61000u);
    CHECK_EQ_INT(0, c.length_s);
    CHECK(!tc_clock_overtime(&c, 62000u, true));
}

static void ended_line_returns_to_neutral_but_stays_online(void)
{
    tc_session_t s;
    tc_clock_t c;
    tc_link_state_t link;
    tc_session_init(&s);
    tc_clock_init(&c);
    tc_line_t l = state_line(0x8000A0, true, 120);
    tc_session_apply(&s, &l, &c, 0);
    tc_line_t end = { 0 };
    end.type = TC_LINE_ENDED;
    tc_session_apply(&s, &end, &c, 1000);
    tc_session_link_state(&s, 1000, &link);
    CHECK(link.online);
    CHECK_EQ_INT(TC_COLOR_BLACK, link.color);
    CHECK(!link.has_deviation);
}

static void status_goes_out_first_then_every_second(void)
{
    tc_session_t s;
    tc_clock_t c;
    uint32_t t;
    bool run;
    bool a;
    tc_session_init(&s);
    tc_clock_init(&c);
    CHECK(tc_session_status_due(&s, &c, 0, &t, &run, &a));
    CHECK_EQ_INT(0, t);
    CHECK(!run);
    CHECK(!tc_session_status_due(&s, &c, 999, &t, &run, &a));
    CHECK(tc_session_status_due(&s, &c, 1000, &t, &run, &a));
}

static void status_goes_out_at_once_on_start_pause_and_reset(void)
{
    tc_session_t s;
    tc_clock_t c;
    uint32_t t;
    bool run;
    bool a;
    tc_session_init(&s);
    tc_clock_init(&c);
    tc_session_status_due(&s, &c, 0, &t, &run, &a);

    tc_clock_tap(&c, 100);
    CHECK(tc_session_status_due(&s, &c, 100, &t, &run, &a));
    CHECK(run);

    tc_session_status_due(&s, &c, 5100, &t, &run, &a);
    CHECK_EQ_INT(5, t);
    tc_clock_long_press(&c, 5200);
    CHECK(tc_session_status_due(&s, &c, 5200, &t, &run, &a));
    CHECK(!run);
    CHECK_EQ_INT(5, t);

    tc_clock_long_press(&c, 5300);
    CHECK(tc_session_status_due(&s, &c, 5300, &t, &run, &a));
    CHECK_EQ_INT(0, t);
}

static tc_line_t length_line(uint32_t length_s)
{
    tc_line_t l = { 0 };
    l.type = TC_LINE_LENGTH;
    l.length_s = length_s;
    return l;
}

/* A restarted laptop program sends L first; the old red must not come back with it (#73) */
static void a_reconnect_shows_neutral_until_the_first_state_line(void)
{
    tc_session_t s;
    tc_clock_t c;
    tc_link_state_t link;
    tc_session_init(&s);
    tc_clock_init(&c);
    tc_line_t red = state_line(0xFF0000, true, 60);
    tc_session_apply(&s, &red, &c, 10000);

    /* 3.5 s of silence: offline, then the new program's L */
    tc_line_t l = length_line(1800);
    tc_session_apply(&s, &l, &c, 13500);
    tc_session_link_state(&s, 13500, &link);
    CHECK(link.online);
    CHECK_EQ_INT(TC_COLOR_BLACK, link.color);
    CHECK(!link.has_deviation);
    CHECK_EQ_INT(1800, c.length_s);

    tc_line_t green = state_line(0x00A000, false, 0);
    tc_session_apply(&s, &green, &c, 13700);
    tc_session_link_state(&s, 13700, &link);
    CHECK_EQ_INT(0x00A000, link.color);
}

/* A short gap that never went offline keeps the state, so a slow laptop never flashes neutral */
static void a_gap_below_the_timeout_keeps_the_state(void)
{
    tc_session_t s;
    tc_clock_t c;
    tc_link_state_t link;
    tc_session_init(&s);
    tc_clock_init(&c);
    tc_line_t red = state_line(0xFF0000, true, 60);
    tc_session_apply(&s, &red, &c, 10000);
    tc_line_t l = length_line(1800);
    tc_session_apply(&s, &l, &c, 12999);
    tc_session_link_state(&s, 12999, &link);
    CHECK_EQ_INT(0xFF0000, link.color);
    CHECK(link.has_deviation);
    CHECK_EQ_INT(60, link.deviation_s);
}

/* A state line as the first line after the reconnect applies directly */
static void a_state_line_after_a_reconnect_applies(void)
{
    tc_session_t s;
    tc_clock_t c;
    tc_link_state_t link;
    tc_session_init(&s);
    tc_clock_init(&c);
    tc_line_t red = state_line(0xFF0000, true, 60);
    tc_session_apply(&s, &red, &c, 10000);
    tc_line_t green = state_line(0x00A000, true, -5);
    tc_session_apply(&s, &green, &c, 20000);
    tc_session_link_state(&s, 20000, &link);
    CHECK_EQ_INT(0x00A000, link.color);
    CHECK_EQ_INT(-5, link.deviation_s);
}

/*
 * Runs the link loop's status check for 10 minutes of a running clock, polled at the given steps
 * from a start that is not aligned to the clock's seconds, and checks that every status line
 * carries exactly the next second (#73)
 */
static int status_lines_over_ten_minutes(uint32_t (*next_step)(uint32_t *), uint32_t start_ms)
{
    tc_session_t s;
    tc_clock_t c;
    uint32_t t;
    bool run;
    bool a;
    tc_session_init(&s);
    tc_clock_init(&c);
    tc_clock_tap(&c, start_ms);

    uint32_t seed = 12345u;
    uint32_t now = start_ms;
    uint32_t expected = 0;
    int lines = 0;
    int wrong = 0;
    while (now - start_ms < 600000u) {
        if (tc_session_status_due(&s, &c, now, &t, &run, &a)) {
            if (lines > 0 && t != expected + 1u) {
                if (wrong == 0) {
                    printf("t jumped from %u to %u at %u ms\n", (unsigned)expected, (unsigned)t, (unsigned)now);
                }
                wrong++;
            }
            expected = t;
            lines++;
        }
        now += next_step(&seed);
    }
    CHECK_EQ_INT(0, wrong);
    return lines;
}

static uint32_t step_53_ms(uint32_t *seed)
{
    (void)seed;
    return 53u;
}

/* 1 to 50 ms, as the 50 ms read timeout of the link loop returns early whenever bytes arrive */
static uint32_t step_jittered(uint32_t *seed)
{
    *seed = *seed * 1103515245u + 12345u;
    return 1u + (*seed >> 16) % 50u;
}

static void running_status_carries_every_second_exactly_once(void)
{
    /* t runs from 0 to 599 within the 600 s, so 600 lines, each one second after the last */
    CHECK_EQ_INT(600, status_lines_over_ten_minutes(step_53_ms, 37u));
    CHECK_EQ_INT(600, status_lines_over_ten_minutes(step_jittered, 737u));
}

static tc_line_t start_line(void)
{
    tc_line_t l = { 0 };
    l.type = TC_LINE_START;
    return l;
}

/* #72: the start line starts a fresh clock at 0 */
static void a_start_line_starts_a_fresh_clock(void)
{
    tc_session_t s;
    tc_clock_t c;
    tc_session_init(&s);
    tc_clock_init(&c);
    tc_line_t l = start_line();
    tc_session_apply(&s, &l, &c, 2000);
    CHECK(tc_clock_running(&c));
    CHECK(c.auto_hint);
    CHECK_EQ_INT(0, tc_clock_seconds(&c, 2000));
    CHECK_EQ_INT(3, tc_clock_seconds(&c, 5000));
    CHECK(tc_session_online(&s, 2000));
}

/* An ignored start line changes nothing on the clock but keeps the link alive like any valid line */
static void an_ignored_start_line_still_counts_as_contact(void)
{
    tc_session_t s;
    tc_clock_t c;
    tc_link_state_t link;
    tc_session_init(&s);
    tc_clock_init(&c);
    tc_line_t state = state_line(0x00A000, true, 30);
    tc_session_apply(&s, &state, &c, 0);
    tc_clock_tap(&c, 0);
    tc_clock_long_press(&c, 4000); /* paused at 4 s */

    tc_line_t l = start_line();
    tc_session_apply(&s, &l, &c, 2500);
    CHECK(!tc_clock_running(&c));
    CHECK_EQ_INT(4, tc_clock_seconds(&c, 9000));
    CHECK(tc_session_online(&s, 5499));
    tc_session_link_state(&s, 5000, &link);
    CHECK_EQ_INT(0x00A000, link.color); /* the state stays */
    CHECK(!tc_session_online(&s, 5500));
}

/* A start line after the link was lost starts from neutral like any first line (#73) */
static void a_start_line_after_a_reconnect_shows_neutral(void)
{
    tc_session_t s;
    tc_clock_t c;
    tc_link_state_t link;
    tc_session_init(&s);
    tc_clock_init(&c);
    tc_line_t state = state_line(0xC00000, true, -90);
    tc_session_apply(&s, &state, &c, 0);
    tc_line_t l = start_line();
    tc_session_apply(&s, &l, &c, 10000);
    tc_session_link_state(&s, 10000, &link);
    CHECK(link.online);
    CHECK_EQ_INT(TC_COLOR_BLACK, link.color);
    CHECK(tc_clock_running(&c));
}

/* #72: auto goes out with every status line, and a change of auto alone sends one at once */
static void status_goes_out_at_once_when_auto_changes(void)
{
    tc_session_t s;
    tc_clock_t c;
    uint32_t t;
    bool run;
    bool a;
    tc_session_init(&s);
    tc_clock_init(&c);
    CHECK(tc_session_status_due(&s, &c, 0, &t, &run, &a));
    CHECK(a);

    /* Started and paused within the first second: t=0, run=false, auto=false */
    tc_clock_tap(&c, 100);
    CHECK(tc_session_status_due(&s, &c, 100, &t, &run, &a));
    CHECK(run);
    CHECK(!a);
    tc_clock_long_press(&c, 500);
    CHECK(tc_session_status_due(&s, &c, 500, &t, &run, &a));
    CHECK(!run);
    CHECK(!a);
    CHECK_EQ_INT(0, t);

    /* The reset by touch changes only auto, and the laptop learns it at once */
    tc_clock_long_press(&c, 600);
    CHECK(tc_session_status_due(&s, &c, 600, &t, &run, &a));
    CHECK_EQ_INT(0, t);
    CHECK(!run);
    CHECK(a);
    CHECK(!tc_session_status_due(&s, &c, 700, &t, &run, &a));

    /* The laptop start ends auto with the run change */
    tc_line_t l = start_line();
    tc_session_apply(&s, &l, &c, 800);
    CHECK(tc_session_status_due(&s, &c, 800, &t, &run, &a));
    CHECK(run);
    CHECK(!a);
}

/* #138: the version cadence of link.c, host-tested */
static void version_goes_out_first_on_coming_online_and_every_10_s(void)
{
    tc_session_t s;
    tc_session_init(&s);
    CHECK(tc_session_version_due(&s, 100, false));
    CHECK(!tc_session_version_due(&s, 200, false));
    CHECK(!tc_session_version_due(&s, 100 + TC_VERSION_PERIOD_MS - 1, false));
    CHECK(tc_session_version_due(&s, 100 + TC_VERSION_PERIOD_MS, false));

    /* Coming online sends at once, and the period counts from there */
    CHECK(tc_session_version_due(&s, 100 + TC_VERSION_PERIOD_MS + 5, true));
    CHECK(!tc_session_version_due(&s, 100 + 2 * TC_VERSION_PERIOD_MS, false));
    CHECK(tc_session_version_due(&s, 105 + 2 * TC_VERSION_PERIOD_MS, false));
}

static void version_cadence_survives_tick_wraparound(void)
{
    tc_session_t s;
    tc_session_init(&s);
    CHECK(tc_session_version_due(&s, UINT32_MAX - 1000u, false));
    CHECK(!tc_session_version_due(&s, 1000u, false));
    CHECK(tc_session_version_due(&s, TC_VERSION_PERIOD_MS - 1001u, false));
}

/* #138: every timer_core function ignores NULL arguments, as framer, line and snapshot do */
static void null_arguments_are_ignored(void)
{
    tc_session_t s;
    tc_clock_t c;
    tc_line_t l = {.type = TC_LINE_LENGTH, .length_s = 60};
    tc_link_state_t link = {.online = true, .color = 0x123456u};
    uint32_t t;
    bool run;
    bool auto_start;
    tc_session_init(NULL);
    tc_session_init(&s);
    tc_clock_init(&c);
    tc_session_apply(NULL, &l, &c, 0);
    tc_session_apply(&s, NULL, &c, 0);
    tc_session_apply(&s, &l, NULL, 0);
    CHECK(!s.received_any);
    CHECK(!tc_session_online(NULL, 0));
    tc_session_link_state(NULL, 0, &link);
    tc_session_link_state(&s, 0, NULL);
    CHECK(link.online);
    CHECK_EQ_INT(0x123456u, link.color);
    CHECK(!tc_session_status_due(NULL, &c, 0, &t, &run, &auto_start));
    CHECK(!tc_session_status_due(&s, NULL, 0, &t, &run, &auto_start));
    CHECK(!tc_session_status_due(&s, &c, 0, NULL, &run, &auto_start));
    CHECK(!tc_session_status_due(&s, &c, 0, &t, NULL, &auto_start));
    CHECK(!tc_session_status_due(&s, &c, 0, &t, &run, NULL));
    CHECK(!s.sent_any);
    CHECK(!tc_session_version_due(NULL, 0, true));
}

/* #9: the brightness line sets the brightness and nothing else, and it is no reason for a status line */
static void a_brightness_line_changes_only_the_brightness(void)
{
    tc_session_t s;
    tc_session_t before;
    tc_clock_t c;
    tc_clock_t clock_before;
    uint32_t t;
    bool run;
    bool a;
    tc_session_init(&s);
    tc_clock_init(&c);
    CHECK_EQ_INT(80, s.brightness);
    tc_line_t state = { .type = TC_LINE_STATE, .color = 0xC00000, .has_deviation = true, .deviation_s = -45 };
    tc_line_t length = { .type = TC_LINE_LENGTH, .length_s = 2700 };
    tc_session_apply(&s, &length, &c, 0);
    tc_session_apply(&s, &state, &c, 0);
    tc_clock_tap(&c, 0);
    tc_session_apply(&s, &state, &c, 4500);
    CHECK(tc_session_status_due(&s, &c, 5000, &t, &run, &a));

    before = s;
    clock_before = c;
    tc_line_t bright = { .type = TC_LINE_BRIGHTNESS, .brightness = 45 };
    tc_session_apply(&s, &bright, &c, 5100);
    CHECK_EQ_INT(45, s.brightness);
    CHECK_EQ_INT(5100, s.last_rx_ms);
    CHECK_EQ_INT(before.color, s.color);
    CHECK_EQ_INT(before.deviation_s, s.deviation_s);
    CHECK_EQ_INT(before.has_deviation, s.has_deviation);
    CHECK_EQ_INT(before.starts, s.starts);
    CHECK_EQ_INT(before.has_state, s.has_state);
    CHECK_EQ_INT(clock_before.length_s, c.length_s);
    CHECK_EQ_INT(clock_before.touches, c.touches);
    CHECK_EQ_INT(tc_clock_elapsed_ms(&clock_before, 5100), tc_clock_elapsed_ms(&c, 5100));
    CHECK(tc_clock_running(&c));
    CHECK(!tc_session_status_due(&s, &c, 5100, &t, &run, &a));
    CHECK(tc_session_status_due(&s, &c, 6000, &t, &run, &a));
    CHECK_EQ_INT(6, t);

    /* The value belongs to the timer: a lost link and the neutral reset after it leave it alone */
    tc_session_apply(&s, &state, &c, 60000);
    CHECK_EQ_INT(45, s.brightness);
}

int main(void)
{
    RUN(a_brightness_line_changes_only_the_brightness);
    RUN(version_goes_out_first_on_coming_online_and_every_10_s);
    RUN(version_cadence_survives_tick_wraparound);
    RUN(null_arguments_are_ignored);
    RUN(offline_until_the_first_line);
    RUN(state_line_sets_colour_and_deviation_and_goes_online);
    RUN(link_is_lost_after_three_seconds_without_a_line);
    RUN(online_check_survives_tick_wraparound);
    RUN(length_line_sets_the_clock_length);
    RUN(null_length_clears_the_length_and_its_overtime);
    RUN(ended_line_returns_to_neutral_but_stays_online);
    RUN(status_goes_out_first_then_every_second);
    RUN(status_goes_out_at_once_on_start_pause_and_reset);
    RUN(running_status_carries_every_second_exactly_once);
    RUN(a_reconnect_shows_neutral_until_the_first_state_line);
    RUN(a_gap_below_the_timeout_keeps_the_state);
    RUN(a_state_line_after_a_reconnect_applies);
    RUN(a_start_line_starts_a_fresh_clock);
    RUN(an_ignored_start_line_still_counts_as_contact);
    RUN(a_start_line_after_a_reconnect_shows_neutral);
    RUN(status_goes_out_at_once_when_auto_changes);
    return TEST_RESULT();
}
