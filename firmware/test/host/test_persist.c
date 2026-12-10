#include "test.h"
#include "timer_core/persist.h"
#include "timer_core/restore.h"

/* Runs one step as link.c does: ask, and report success */
static tc_persist_action_t step(tc_persist_t *p, const tc_clock_t *c, uint32_t now)
{
    tc_persist_action_t a = tc_persist_due(p, c, now);
    if (a != TC_PERSIST_NONE) {
        tc_persist_done(p, a, c, now);
    }
    return a;
}

static void a_clock_at_zero_has_no_record(void)
{
    tc_persist_t p;
    tc_clock_t c;
    tc_clock_init(&c);
    tc_persist_init(&p, false);
    CHECK_EQ_INT(TC_PERSIST_NONE, step(&p, &c, 0));

    /* A record left from an earlier boot is erased once */
    tc_persist_init(&p, true);
    CHECK_EQ_INT(TC_PERSIST_ERASE, step(&p, &c, 0));
    CHECK_EQ_INT(TC_PERSIST_NONE, step(&p, &c, 100));
}

static void a_running_clock_is_written_at_start_and_every_10_s(void)
{
    tc_persist_t p;
    tc_clock_t c;
    tc_clock_init(&c);
    tc_persist_init(&p, false);
    tc_clock_tap(&c, 1000);
    CHECK_EQ_INT(TC_PERSIST_WRITE, step(&p, &c, 1000));
    CHECK_EQ_INT(TC_PERSIST_NONE, step(&p, &c, 1050));
    CHECK_EQ_INT(TC_PERSIST_NONE, step(&p, &c, 10999));
    CHECK_EQ_INT(TC_PERSIST_WRITE, step(&p, &c, 11000));
    CHECK_EQ_INT(TC_PERSIST_NONE, step(&p, &c, 20999));
    CHECK_EQ_INT(TC_PERSIST_WRITE, step(&p, &c, 21000));
}

static void a_pause_a_new_length_and_a_reset_are_written_at_once(void)
{
    tc_persist_t p;
    tc_clock_t c;
    tc_clock_init(&c);
    tc_persist_init(&p, false);
    tc_clock_tap(&c, 0);
    step(&p, &c, 0);

    tc_clock_set_length(&c, 2700);
    CHECK_EQ_INT(TC_PERSIST_WRITE, step(&p, &c, 500));
    tc_clock_long_press(&c, 4000); /* pause at 4 s */
    CHECK_EQ_INT(TC_PERSIST_WRITE, step(&p, &c, 4000));
    /* A paused clock is not written again */
    CHECK_EQ_INT(TC_PERSIST_NONE, step(&p, &c, 60000));
    tc_clock_long_press(&c, 61000); /* reset to 0 */
    CHECK_EQ_INT(TC_PERSIST_ERASE, step(&p, &c, 61000));
    CHECK_EQ_INT(TC_PERSIST_NONE, step(&p, &c, 62000));
}

/* B1 a: after "ended" the record goes and stays gone until the speaker touches the timer */
static void ended_erases_and_stops_writes_until_a_touch(void)
{
    tc_persist_t p;
    tc_clock_t c;
    tc_clock_init(&c);
    tc_persist_init(&p, false);
    tc_clock_tap(&c, 0);
    step(&p, &c, 0);

    tc_persist_ended(&p, &c);
    CHECK_EQ_INT(TC_PERSIST_ERASE, step(&p, &c, 1000));
    /* The clock runs on, nothing is written */
    CHECK_EQ_INT(TC_PERSIST_NONE, step(&p, &c, 11000));
    CHECK_EQ_INT(TC_PERSIST_NONE, step(&p, &c, 600000));

    /* A long press pauses: writes are back */
    tc_clock_long_press(&c, 601000);
    CHECK_EQ_INT(TC_PERSIST_WRITE, step(&p, &c, 601000));
}

static void a_tap_while_running_after_ended_brings_the_writes_back(void)
{
    tc_persist_t p;
    tc_clock_t c;
    tc_clock_init(&c);
    tc_persist_init(&p, false);
    tc_clock_tap(&c, 0);
    step(&p, &c, 0);
    tc_persist_ended(&p, &c);
    step(&p, &c, 100);

    tc_clock_tap(&c, 5000); /* no effect on the clock, but the speaker is there */
    CHECK_EQ_INT(TC_PERSIST_WRITE, step(&p, &c, 5000));
}

/* #72: a laptop start counts as a touch, so after "ended" the next talk is kept again */
static void a_laptop_start_after_ended_writes_again(void)
{
    tc_persist_t p;
    tc_clock_t c;
    tc_clock_init(&c);
    tc_persist_init(&p, false);
    tc_clock_tap(&c, 0);
    step(&p, &c, 0);
    tc_persist_ended(&p, &c);
    CHECK_EQ_INT(TC_PERSIST_ERASE, step(&p, &c, 1000));
    tc_clock_long_press(&c, 2000); /* pause */
    tc_clock_long_press(&c, 3000); /* reset to 0, fresh again */
    step(&p, &c, 3000);
    tc_persist_ended(&p, &c); /* the demo ends again before the talk */
    CHECK_EQ_INT(TC_PERSIST_NONE, step(&p, &c, 4000));

    CHECK(tc_clock_laptop_start(&c, 5000));
    CHECK_EQ_INT(TC_PERSIST_WRITE, step(&p, &c, 5000));
    CHECK_EQ_INT(TC_PERSIST_WRITE, step(&p, &c, 15000));
}

/* An ignored start line is no touch: after "ended" nothing is written */
static void an_ignored_laptop_start_after_ended_writes_nothing(void)
{
    tc_persist_t p;
    tc_clock_t c;
    tc_clock_init(&c);
    tc_persist_init(&p, false);
    tc_clock_tap(&c, 0);
    step(&p, &c, 0);
    tc_persist_ended(&p, &c);
    step(&p, &c, 1000);
    CHECK(!tc_clock_laptop_start(&c, 2000));
    CHECK_EQ_INT(TC_PERSIST_NONE, step(&p, &c, 20000));
}

static void a_restored_time_is_kept_with_its_mark(void)
{
    tc_persist_t p;
    tc_clock_t c;
    tc_clock_init(&c);
    tc_persist_init(&p, true);
    tc_clock_restore_paused(&c, 2292000, 2700);
    CHECK_EQ_INT(TC_PERSIST_WRITE, step(&p, &c, 0));
    CHECK_EQ_INT(TC_PERSIST_NONE, step(&p, &c, 50000));
    /* Resumed: the mark is gone from the record at once */
    tc_clock_tap(&c, 60000);
    CHECK_EQ_INT(TC_PERSIST_WRITE, step(&p, &c, 60000));
}

static void a_failed_write_is_retried_after_a_second(void)
{
    tc_persist_t p;
    tc_clock_t c;
    tc_clock_init(&c);
    tc_persist_init(&p, false);
    tc_clock_tap(&c, 0);
    CHECK_EQ_INT(TC_PERSIST_WRITE, tc_persist_due(&p, &c, 0));
    tc_persist_failed(&p, 0);
    CHECK_EQ_INT(TC_PERSIST_NONE, tc_persist_due(&p, &c, 999));
    CHECK_EQ_INT(TC_PERSIST_WRITE, tc_persist_due(&p, &c, 1000));
}

/* B1 b: a restored time nobody resumes within 3 min of uptime is dropped */
static void an_untouched_restore_expires_after_3_minutes(void)
{
    tc_clock_t c;
    tc_clock_init(&c);
    tc_clock_restore_paused(&c, 2292000, 2700);
    CHECK(!tc_restore_expired(&c, TC_RESTORE_DROP_MS - 1u));
    CHECK(tc_restore_expired(&c, TC_RESTORE_DROP_MS));

    tc_clock_tap(&c, 1000);
    CHECK(!tc_restore_expired(&c, TC_RESTORE_DROP_MS));
    tc_clock_t plain;
    tc_clock_init(&plain);
    CHECK(!tc_restore_expired(&plain, TC_RESTORE_DROP_MS));
    CHECK(!tc_restore_expired(NULL, TC_RESTORE_DROP_MS));
}

/* Review S6 */
static void a_full_or_newer_partition_is_erased_and_retried_once(void)
{
    CHECK_EQ_INT(TC_NVS_USE, tc_nvs_init_action(TC_NVS_INIT_OK, false));
    CHECK_EQ_INT(TC_NVS_USE, tc_nvs_init_action(TC_NVS_INIT_OK, true));
    CHECK_EQ_INT(TC_NVS_ERASE_AND_RETRY, tc_nvs_init_action(TC_NVS_INIT_NO_FREE_PAGES, false));
    CHECK_EQ_INT(TC_NVS_ERASE_AND_RETRY, tc_nvs_init_action(TC_NVS_INIT_NEW_VERSION, false));
    CHECK_EQ_INT(TC_NVS_WITHOUT, tc_nvs_init_action(TC_NVS_INIT_NO_FREE_PAGES, true));
    CHECK_EQ_INT(TC_NVS_WITHOUT, tc_nvs_init_action(TC_NVS_INIT_OTHER_ERROR, false));
}

static void null_arguments_are_ignored(void)
{
    tc_clock_t c;
    tc_clock_init(&c);
    tc_persist_init(NULL, true);
    CHECK_EQ_INT(TC_PERSIST_NONE, tc_persist_due(NULL, &c, 0));
    tc_persist_done(NULL, TC_PERSIST_WRITE, &c, 0);
    tc_persist_failed(NULL, 0);
    tc_persist_ended(NULL, &c);
}

int main(void)
{
    RUN(a_clock_at_zero_has_no_record);
    RUN(a_running_clock_is_written_at_start_and_every_10_s);
    RUN(a_pause_a_new_length_and_a_reset_are_written_at_once);
    RUN(ended_erases_and_stops_writes_until_a_touch);
    RUN(a_tap_while_running_after_ended_brings_the_writes_back);
    RUN(a_laptop_start_after_ended_writes_again);
    RUN(an_ignored_laptop_start_after_ended_writes_nothing);
    RUN(a_restored_time_is_kept_with_its_mark);
    RUN(a_failed_write_is_retried_after_a_second);
    RUN(an_untouched_restore_expires_after_3_minutes);
    RUN(a_full_or_newer_partition_is_erased_and_retried_once);
    RUN(null_arguments_are_ignored);
    return TEST_RESULT();
}
