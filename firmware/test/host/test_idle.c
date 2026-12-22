#include "test.h"
#include "timer_core/clock.h"
#include "timer_core/idle.h"
#include "timer_core/session.h"

/* A board on the desk: clock at 00:00, the laptop connected and sending its state every second */
typedef struct {
    tc_idle_t idle;
    tc_clock_t clock;
    tc_session_t session;
} rig_t;

static void rig_init(rig_t *r, uint32_t now_ms)
{
    tc_idle_init(&r->idle, now_ms);
    tc_clock_init(&r->clock);
    tc_session_init(&r->session);
}

static bool update(rig_t *r, uint32_t now_ms)
{
    return tc_idle_update(&r->idle, now_ms, &r->clock, &r->session, false);
}

static void state_line(rig_t *r, uint32_t now_ms, uint32_t color, bool has_deviation, int32_t deviation_s)
{
    tc_line_t line = {.type = TC_LINE_STATE, .color = color, .has_deviation = has_deviation, .deviation_s = deviation_s};
    tc_session_apply(&r->session, &line, &r->clock, now_ms);
}

static void line_of(rig_t *r, uint32_t now_ms, tc_line_type_t type, uint32_t length_s)
{
    tc_line_t line = {.type = type, .length_s = length_s};
    tc_session_apply(&r->session, &line, &r->clock, now_ms);
}

/*
 * The laptop online the whole time: the same state line every second from from_ms up to to_ms (not
 * included), with a UI tick after each, as on the board. Returns whether the screensaver shows at the end.
 */
static bool online_until(rig_t *r, uint32_t from_ms, uint32_t to_ms, uint32_t color, bool has_deviation,
                         int32_t deviation_s)
{
    bool shown = false;
    for (uint32_t now = from_ms; now < to_ms; now += 1000) {
        state_line(r, now, color, has_deviation, deviation_s);
        shown = update(r, now);
    }
    return shown;
}

static void idle_at_zero_shows_after_five_minutes(void)
{
    rig_t r;
    rig_init(&r, 1000);
    CHECK(!update(&r, 1000));
    CHECK(!update(&r, 1000 + TC_IDLE_MS - 1));
    CHECK(update(&r, 1000 + TC_IDLE_MS));
    CHECK(update(&r, 1000 + TC_IDLE_MS + 60000));
}

static void never_during_the_startup_screen(void)
{
    rig_t r;
    rig_init(&r, 0);
    CHECK(!tc_idle_update(&r.idle, TC_IDLE_MS, &r.clock, &r.session, true));
    CHECK(tc_idle_update(&r.idle, TC_IDLE_MS + 100, &r.clock, &r.session, false));
}

static void never_while_running_and_counts_from_the_pause(void)
{
    rig_t r;
    rig_init(&r, 0);
    tc_clock_tap(&r.clock, 100);
    CHECK(!update(&r, 100));
    CHECK(!update(&r, 2u * TC_IDLE_MS));
    /* Paused at 10:00 with a long press: the pause is a touch, the idle time starts there */
    tc_clock_long_press(&r.clock, 2u * TC_IDLE_MS);
    CHECK(!update(&r, 2u * TC_IDLE_MS));
    CHECK(!update(&r, 3u * TC_IDLE_MS - 1));
    CHECK(update(&r, 3u * TC_IDLE_MS));
}

static void a_paused_clock_in_overtime_gets_it_too(void)
{
    rig_t r;
    rig_init(&r, 0);
    tc_clock_set_length(&r.clock, 60);
    update(&r, 0);
    tc_clock_tap(&r.clock, 0);
    update(&r, 0);
    tc_clock_long_press(&r.clock, 120000);
    CHECK(tc_clock_overtime(&r.clock, 120000, true));
    CHECK(!update(&r, 120000));
    CHECK(update(&r, 120000 + TC_IDLE_MS));
}

static void a_touch_before_it_shows_starts_the_idle_time_over(void)
{
    rig_t r;
    rig_init(&r, 0);
    update(&r, 0);
    /* Long press on a stopped clock: a reset, still a touch */
    tc_clock_long_press(&r.clock, TC_IDLE_MS - 1000);
    CHECK(!update(&r, TC_IDLE_MS - 1000));
    CHECK(!update(&r, TC_IDLE_MS));
    CHECK(update(&r, 2u * TC_IDLE_MS - 1000));
}

/*
 * The wake itself; that the touch goes no further (decision 6) is main/saver.c with LVGL and is
 * checked on the board
 */
static void a_wake_ends_it_and_starts_the_idle_time_over(void)
{
    rig_t r;
    rig_init(&r, 0);
    CHECK(update(&r, TC_IDLE_MS));
    tc_idle_wake(&r.idle, TC_IDLE_MS + 500);
    CHECK(!update(&r, TC_IDLE_MS + 600));
    /* Five minutes after the wake it comes back */
    CHECK(!update(&r, 2u * TC_IDLE_MS + 499));
    CHECK(update(&r, 2u * TC_IDLE_MS + 500));
}

static void a_new_length_wakes_the_same_one_does_not(void)
{
    rig_t r;
    rig_init(&r, 0);
    line_of(&r, 0, TC_LINE_LENGTH, 1500);
    update(&r, 0);
    CHECK(update(&r, TC_IDLE_MS));
    line_of(&r, TC_IDLE_MS + 100, TC_LINE_LENGTH, 1500);
    CHECK(update(&r, TC_IDLE_MS + 100));
    line_of(&r, TC_IDLE_MS + 200, TC_LINE_LENGTH, 1800);
    CHECK(!update(&r, TC_IDLE_MS + 200));
}

static void a_start_line_wakes_and_starts_a_fresh_clock(void)
{
    rig_t r;
    rig_init(&r, 0);
    CHECK(update(&r, TC_IDLE_MS));
    line_of(&r, TC_IDLE_MS + 100, TC_LINE_START, 0);
    CHECK(tc_clock_running(&r.clock));
    CHECK(!update(&r, TC_IDLE_MS + 100));
}

static void an_ignored_start_line_still_wakes(void)
{
    rig_t r;
    rig_init(&r, 0);
    tc_clock_tap(&r.clock, 0);
    tc_clock_long_press(&r.clock, 60000);
    update(&r, 60000);
    CHECK(update(&r, 60000 + TC_IDLE_MS));
    line_of(&r, 60000 + TC_IDLE_MS + 100, TC_LINE_START, 0);
    CHECK(!tc_clock_running(&r.clock));
    CHECK(!update(&r, 60000 + TC_IDLE_MS + 100));
}

static void a_repeated_state_keeps_it_a_changed_state_wakes(void)
{
    rig_t r;
    rig_init(&r, 0);
    uint32_t now = 0;
    for (; now < TC_IDLE_MS; now += 1000) {
        state_line(&r, now, 0x1a9e3a, false, 0);
        update(&r, now);
    }
    state_line(&r, now, 0x1a9e3a, false, 0);
    CHECK(update(&r, now));
    state_line(&r, now + 1000, 0x1a9e3a, false, 0);
    CHECK(update(&r, now + 1000));
    state_line(&r, now + 2000, 0xc00000, false, 0);
    CHECK(!update(&r, now + 2000));
}

static void a_deviation_change_wakes(void)
{
    rig_t r;
    rig_init(&r, 0);
    CHECK(online_until(&r, 0, TC_IDLE_MS + 1000, 0x000000, true, -30));
    state_line(&r, TC_IDLE_MS + 1000, 0x000000, true, -20);
    CHECK(!update(&r, TC_IDLE_MS + 1000));

    /* The deviation line going away, with the link online throughout */
    rig_init(&r, 0);
    CHECK(online_until(&r, 0, TC_IDLE_MS + 1000, 0x000000, true, -30));
    state_line(&r, TC_IDLE_MS + 1000, 0x000000, false, 0);
    CHECK(!update(&r, TC_IDLE_MS + 1000));
}

static void an_end_line_after_a_show_wakes(void)
{
    rig_t r;
    rig_init(&r, 0);
    CHECK(online_until(&r, 0, TC_IDLE_MS + 1000, 0x1a9e3a, true, 5));
    CHECK(tc_session_online(&r.session, TC_IDLE_MS + 1000));
    line_of(&r, TC_IDLE_MS + 1000, TC_LINE_ENDED, 0);
    CHECK(!update(&r, TC_IDLE_MS + 1000));
}

/*
 * A replug or a laptop waking from sleep: the laptop sends L first, then its last state (#73),
 * with a UI tick in between. The neutral reset of the reconnect must not count as a change.
 */
static void a_reconnect_with_the_length_first_keeps_it(void)
{
    rig_t r;
    rig_init(&r, 0);
    line_of(&r, 0, TC_LINE_LENGTH, 1500);
    CHECK(online_until(&r, 0, TC_IDLE_MS + 1000, 0x1a9e3a, true, 5));
    /* Link lost; back a minute later, L first */
    uint32_t back = TC_IDLE_MS + 60000;
    CHECK(update(&r, back - 100));
    line_of(&r, back, TC_LINE_LENGTH, 1500);
    CHECK(update(&r, back));
    CHECK(update(&r, back + 100));
    state_line(&r, back + 300, 0x1a9e3a, true, 5);
    CHECK(update(&r, back + 300));
    /* A laptop program started fresh sends only L, then the state of its show a while later */
    CHECK(update(&r, back + 1000));
}

/* The same reconnect, but the laptop's state differs from before the loss: that is a change */
static void a_reconnect_with_a_different_state_wakes(void)
{
    rig_t r;
    rig_init(&r, 0);
    CHECK(online_until(&r, 0, TC_IDLE_MS + 1000, 0x1a9e3a, true, 5));
    uint32_t back = TC_IDLE_MS + 60000;
    line_of(&r, back, TC_LINE_LENGTH, 0);
    CHECK(update(&r, back));
    state_line(&r, back + 300, 0xc00000, true, 5);
    CHECK(!update(&r, back + 300));
}

static void link_loss_and_return_with_the_same_state_keep_it(void)
{
    rig_t r;
    rig_init(&r, 0);
    state_line(&r, 0, 0x1a9e3a, false, 0);
    update(&r, 0);
    /* No line from the laptop from here on: the link is lost after 3 s */
    CHECK(update(&r, TC_IDLE_MS));
    CHECK(!tc_session_online(&r.session, TC_IDLE_MS));
    /* Back with the same state: neither going nor coming back wakes it */
    state_line(&r, TC_IDLE_MS + 60000, 0x1a9e3a, false, 0);
    CHECK(tc_session_online(&r.session, TC_IDLE_MS + 60000));
    CHECK(update(&r, TC_IDLE_MS + 60000));
}

static void survives_the_millisecond_counter_wrapping(void)
{
    rig_t r;
    uint32_t boot = UINT32_MAX - 1000u;
    rig_init(&r, boot);
    CHECK(!update(&r, boot));
    CHECK(!update(&r, boot + TC_IDLE_MS - 1));
    CHECK(update(&r, boot + TC_IDLE_MS));
}

static void drift_starts_in_the_middle_and_moves_1_px_per_step(void)
{
    int32_t x;
    int32_t y;
    tc_drift_pos(0, 288, 208, &x, &y);
    CHECK_EQ_INT(144, x);
    CHECK_EQ_INT(104, y);
    tc_drift_pos(TC_DRIFT_STEP_MS - 1, 288, 208, &x, &y);
    CHECK_EQ_INT(144, x);
    tc_drift_pos(TC_DRIFT_STEP_MS, 288, 208, &x, &y);
    CHECK_EQ_INT(145, x);
    CHECK_EQ_INT(105, y);
}

static void drift_bounces_off_the_edges(void)
{
    int32_t x;
    int32_t y;
    /* y reaches 208 after 104 steps, then turns */
    tc_drift_pos(104u * TC_DRIFT_STEP_MS, 288, 208, &x, &y);
    CHECK_EQ_INT(208, y);
    CHECK_EQ_INT(248, x);
    tc_drift_pos(105u * TC_DRIFT_STEP_MS, 288, 208, &x, &y);
    CHECK_EQ_INT(207, y);
    CHECK_EQ_INT(249, x);
    /* x reaches 288 after 144 steps, then turns */
    tc_drift_pos(145u * TC_DRIFT_STEP_MS, 288, 208, &x, &y);
    CHECK_EQ_INT(287, x);
}

static void drift_stays_in_its_room(void)
{
    bool inside = true;
    bool moved_each_step = true;
    int32_t px = 0;
    int32_t py = 0;
    for (uint32_t step = 0; step < 5000u; step++) {
        int32_t x;
        int32_t y;
        tc_drift_pos(step * TC_DRIFT_STEP_MS, 288, 208, &x, &y);
        inside = inside && x >= 0 && x <= 288 && y >= 0 && y <= 208;
        if (step > 0) {
            int32_t dx = x > px ? x - px : px - x;
            int32_t dy = y > py ? y - py : py - y;
            moved_each_step = moved_each_step && dx == 1 && dy == 1;
        }
        px = x;
        py = y;
    }
    CHECK(inside);
    CHECK(moved_each_step);
    /* At the largest elapsed time (49.7 days; after that the logo jumps once), still inside */
    int32_t x;
    int32_t y;
    tc_drift_pos(UINT32_MAX, 288, 208, &x, &y);
    CHECK(x >= 0 && x <= 288 && y >= 0 && y <= 208);
    tc_drift_pos(1000000, 0, 0, &x, &y);
    CHECK_EQ_INT(0, x);
    CHECK_EQ_INT(0, y);
}

static void null_arguments_are_ignored(void)
{
    tc_clock_t clock;
    tc_session_t session;
    tc_idle_t idle;
    tc_clock_init(&clock);
    tc_session_init(&session);
    tc_idle_init(&idle, 0);
    tc_idle_init(NULL, 0);
    tc_idle_wake(NULL, 0);
    CHECK(!tc_idle_update(NULL, TC_IDLE_MS, &clock, &session, false));
    CHECK(!tc_idle_update(&idle, TC_IDLE_MS, NULL, &session, false));
    CHECK(!tc_idle_update(&idle, TC_IDLE_MS, &clock, NULL, false));
    int32_t x = 7;
    tc_drift_pos(0, 10, 10, NULL, &x);
    CHECK_EQ_INT(7, x);
}

/* #9: a new brightness shows its effect; the same value again changes nothing */
static void a_new_brightness_wakes_the_same_one_does_not(void)
{
    rig_t r;
    rig_init(&r, 0);
    tc_line_t line = { .type = TC_LINE_BRIGHTNESS, .brightness = 45 };
    CHECK(!update(&r, 0));
    CHECK(update(&r, TC_IDLE_MS));
    tc_session_apply(&r.session, &line, &r.clock, TC_IDLE_MS + 100);
    CHECK(!update(&r, TC_IDLE_MS + 100));
    CHECK(!update(&r, 2 * TC_IDLE_MS + 99));
    CHECK(update(&r, 2 * TC_IDLE_MS + 100));
    tc_session_apply(&r.session, &line, &r.clock, 2 * TC_IDLE_MS + 200);
    CHECK(update(&r, 2 * TC_IDLE_MS + 200));
}

int main(void)
{
    RUN(a_new_brightness_wakes_the_same_one_does_not);
    RUN(idle_at_zero_shows_after_five_minutes);
    RUN(never_during_the_startup_screen);
    RUN(never_while_running_and_counts_from_the_pause);
    RUN(a_paused_clock_in_overtime_gets_it_too);
    RUN(a_touch_before_it_shows_starts_the_idle_time_over);
    RUN(a_wake_ends_it_and_starts_the_idle_time_over);
    RUN(a_new_length_wakes_the_same_one_does_not);
    RUN(a_start_line_wakes_and_starts_a_fresh_clock);
    RUN(an_ignored_start_line_still_wakes);
    RUN(a_repeated_state_keeps_it_a_changed_state_wakes);
    RUN(a_deviation_change_wakes);
    RUN(an_end_line_after_a_show_wakes);
    RUN(link_loss_and_return_with_the_same_state_keep_it);
    RUN(a_reconnect_with_the_length_first_keeps_it);
    RUN(a_reconnect_with_a_different_state_wakes);
    RUN(survives_the_millisecond_counter_wrapping);
    RUN(drift_starts_in_the_middle_and_moves_1_px_per_step);
    RUN(drift_bounces_off_the_edges);
    RUN(drift_stays_in_its_room);
    RUN(null_arguments_are_ignored);
    return TEST_RESULT();
}
