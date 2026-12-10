#include "test.h"
#include "timer_core/persist.h"
#include "timer_core/restore.h"
#include "timer_core/snapshot.h"

static void check_decision(tc_reset_class_t reason, bool rtc, bool nvs, tc_restore_source_t source, bool running)
{
    tc_restore_t d = tc_restore_decide(reason, rtc, nvs);
    CHECK_EQ_INT((int)source, (int)d.source);
    CHECK_EQ_INT(running ? 1 : 0, d.resume_running ? 1 : 0);
}

/* The chip stayed powered: the talk runs on from RTC memory */
static void a_crash_software_or_usb_reset_resumes_from_rtc(void)
{
    const tc_reset_class_t resumes[] = { TC_RESET_CRASH, TC_RESET_SOFTWARE, TC_RESET_USB };
    for (unsigned i = 0; i < sizeof resumes / sizeof resumes[0]; i++) {
        check_decision(resumes[i], true, false, TC_RESTORE_RTC, true);
        check_decision(resumes[i], true, true, TC_RESTORE_RTC, true);
        /* RTC lost, flash record left: paused, the gap is unknown */
        check_decision(resumes[i], false, true, TC_RESTORE_NVS, false);
        check_decision(resumes[i], false, false, TC_RESTORE_NONE, false);
    }
}

/* The power may have been gone for any time: the newer RTC record, but paused */
static void a_brownout_or_unknown_reset_restores_paused(void)
{
    const tc_reset_class_t paused[] = { TC_RESET_BROWNOUT, TC_RESET_OTHER };
    for (unsigned i = 0; i < sizeof paused / sizeof paused[0]; i++) {
        check_decision(paused[i], true, false, TC_RESTORE_RTC, false);
        check_decision(paused[i], true, true, TC_RESTORE_RTC, false);
        check_decision(paused[i], false, true, TC_RESTORE_NVS, false);
        check_decision(paused[i], false, false, TC_RESTORE_NONE, false);
    }
}

/* After a power-on RTC memory is garbage even if it decodes; only the flash record counts */
static void a_power_on_uses_only_the_flash_record(void)
{
    check_decision(TC_RESET_POWERON, true, false, TC_RESTORE_NONE, false);
    check_decision(TC_RESET_POWERON, true, true, TC_RESTORE_NVS, false);
    check_decision(TC_RESET_POWERON, false, true, TC_RESTORE_NVS, false);
    check_decision(TC_RESET_POWERON, false, false, TC_RESTORE_NONE, false);
}

static tc_clock_t fresh_clock(uint32_t length_s)
{
    tc_clock_t c;
    tc_clock_init(&c);
    tc_clock_set_length(&c, length_s);
    return c;
}

/* #72 (N7): a record of a never-used clock is nothing to restore: no "restored" mark, still fresh */
static void a_fresh_record_is_nothing_to_restore(void)
{
    const tc_reset_class_t reasons[] = { TC_RESET_BROWNOUT, TC_RESET_OTHER, TC_RESET_CRASH, TC_RESET_SOFTWARE,
                                         TC_RESET_USB };
    tc_clock_t from = fresh_clock(2700);
    for (unsigned i = 0; i < sizeof reasons / sizeof reasons[0]; i++) {
        tc_clock_t c;
        tc_clock_init(&c);
        tc_restore_t d = tc_restore_apply(&c, reasons[i], &from, NULL);
        CHECK_EQ_INT(TC_RESTORE_RTC, d.source);
        CHECK(d.fresh);
        CHECK(!d.resume_running);
        CHECK(!c.restored);
        CHECK(!tc_clock_running(&c));
        CHECK(tc_clock_auto_armed(&c));
        CHECK_EQ_INT(2700, c.length_s);

        /* Same for a flash record (persist never writes one, but it would not mark either) */
        tc_clock_init(&c);
        d = tc_restore_apply(&c, reasons[i], NULL, &from);
        CHECK_EQ_INT(TC_RESTORE_NVS, d.source);
        CHECK(d.fresh);
        CHECK(!c.restored);
        CHECK(tc_clock_auto_armed(&c));
    }

    /* After a power-on RTC memory is ignored, so nothing at all is taken from it */
    tc_clock_t c;
    tc_clock_init(&c);
    tc_restore_t d = tc_restore_apply(&c, TC_RESET_POWERON, &from, NULL);
    CHECK_EQ_INT(TC_RESTORE_NONE, d.source);
    CHECK(!d.fresh);
    CHECK_EQ_INT(0, c.length_s);
    CHECK(tc_clock_auto_armed(&c));
}

/* The newer fresh RTC record wins over an older flash record that still holds a time */
static void a_fresh_rtc_record_wins_over_an_older_flash_record(void)
{
    tc_clock_t from_rtc = fresh_clock(1800);
    tc_clock_t from_nvs;
    tc_clock_init(&from_nvs);
    tc_clock_restore_paused(&from_nvs, 600000, 2700);
    tc_clock_t c;
    tc_clock_init(&c);
    tc_restore_t d = tc_restore_apply(&c, TC_RESET_BROWNOUT, &from_rtc, &from_nvs);
    CHECK_EQ_INT(TC_RESTORE_RTC, d.source);
    CHECK(d.fresh);
    CHECK(!c.restored);
    CHECK_EQ_INT(0, tc_clock_seconds(&c, 0));
    CHECK_EQ_INT(1800, c.length_s);
}

/* Encodes and decodes like a reboot does, so the fresh flag goes through the stored record */
static tc_clock_t round_trip(const tc_clock_t *clock)
{
    tc_snapshot_t s;
    tc_snapshot_encode(clock, 50000, 1000000u, &s);
    tc_clock_t r;
    tc_clock_init(&r);
    CHECK(tc_snapshot_decode(&s, 800, 1000000u, &r));
    return r;
}

static void check_comes_back_armed(const tc_clock_t *before)
{
    const tc_reset_class_t reasons[] = { TC_RESET_BROWNOUT, TC_RESET_CRASH };
    tc_clock_t from = round_trip(before);
    for (unsigned i = 0; i < sizeof reasons / sizeof reasons[0]; i++) {
        tc_clock_t c;
        tc_clock_init(&c);
        tc_restore_t d = tc_restore_apply(&c, reasons[i], &from, NULL);
        CHECK(d.fresh);
        CHECK(!d.resume_running);
        CHECK(!c.restored);
        CHECK(!tc_clock_running(&c));
        CHECK_EQ_INT(0, tc_clock_seconds(&c, 0));
        CHECK(tc_clock_auto_armed(&c));
        CHECK_EQ_INT(2700, c.length_s);
    }
}

/* #72 decision 1: a clock re-armed by a reset to 0 or by the drop stays armed across a reboot */
static void a_re_armed_record_comes_back_armed(void)
{
    /* Tap, pause, long-press reset to 0: touched before, but re-armed */
    tc_clock_t c;
    tc_clock_init(&c);
    tc_clock_set_length(&c, 2700);
    tc_clock_tap(&c, 0);
    tc_clock_long_press(&c, 30000);
    tc_clock_long_press(&c, 32000);
    CHECK(c.touches > 0);
    CHECK(tc_clock_auto_armed(&c));
    check_comes_back_armed(&c);

    /* A restored time dropped after 3 minutes without a tap */
    tc_clock_init(&c);
    tc_clock_restore_paused(&c, 600000, 2700);
    CHECK(!tc_clock_auto_armed(&c));
    tc_clock_drop_restored(&c);
    CHECK(tc_clock_auto_armed(&c));
    check_comes_back_armed(&c);
}

/* A used clock comes back as before #72: paused and marked, or running on, never armed */
static void a_used_record_restores_the_clock(void)
{
    tc_clock_t from;
    tc_clock_init(&from);
    tc_clock_set_length(&from, 2700);
    tc_clock_tap(&from, 0);
    tc_clock_long_press(&from, 42000);

    tc_clock_t c;
    tc_clock_init(&c);
    tc_restore_t d = tc_restore_apply(&c, TC_RESET_BROWNOUT, &from, NULL);
    CHECK_EQ_INT(TC_RESTORE_RTC, d.source);
    CHECK(!d.fresh);
    CHECK(c.restored);
    CHECK_EQ_INT(42, tc_clock_seconds(&c, 0));
    CHECK_EQ_INT(2700, c.length_s);
    CHECK(!c.fresh);
    CHECK(!tc_clock_auto_armed(&c));

    tc_clock_init(&from);
    tc_clock_laptop_start(&from, 0);
    tc_clock_init(&c);
    d = tc_restore_apply(&c, TC_RESET_CRASH, &from, NULL);
    CHECK(d.resume_running);
    CHECK(tc_clock_running(&c));
    CHECK(!c.fresh);
    CHECK(!tc_clock_auto_armed(&c));

    /* No record at all: a clean, fresh start */
    tc_clock_init(&c);
    d = tc_restore_apply(&c, TC_RESET_BROWNOUT, NULL, NULL);
    CHECK_EQ_INT(TC_RESTORE_NONE, d.source);
    CHECK(tc_clock_auto_armed(&c));
    CHECK_EQ_INT(TC_RESTORE_NONE, tc_restore_apply(NULL, TC_RESET_CRASH, &from, NULL).source);
}

/* The flash record as link.c writes it: encoded with no RTC time, decoded at boot with rtc_now 0 */
static tc_clock_t flash_round_trip(const tc_clock_t *clock, uint32_t now_ms)
{
    tc_snapshot_t s;
    tc_snapshot_encode(clock, now_ms, 0, &s);
    tc_clock_t r;
    tc_clock_init(&r);
    CHECK(tc_snapshot_decode(&s, 800, 0, &r));
    return r;
}

static void check_short_record_is_untouched(const tc_clock_t *from_flash)
{
    tc_clock_t c;
    tc_clock_init(&c);
    tc_restore_t d = tc_restore_apply(&c, TC_RESET_USB, NULL, from_flash);
    CHECK_EQ_INT(TC_RESTORE_NVS, d.source);
    CHECK(d.fresh);
    CHECK(!c.restored);
    CHECK(!tc_clock_running(&c));
    CHECK_EQ_INT(0, tc_clock_seconds(&c, 0));
    CHECK(tc_clock_auto_armed(&c));
    CHECK_EQ_INT(2700, c.length_s);

    /* The boot finds a record it does not want: erased, never written back (bench loop, #132) */
    tc_persist_t p;
    tc_persist_init(&p, true);
    CHECK_EQ_INT(TC_PERSIST_ERASE, tc_persist_due(&p, &c, 1130));
}

/*
 * #132: a start writes the flash record at once; a reset within the next write that loses RTC
 * memory (power cut, or a USB reset on this board) found it under a second old. It came back as a
 * paused, "restored" 00:00 that refused the laptop start, and every boot wrote it back.
 */
static void a_record_under_a_second_old_is_untouched(void)
{
    /* Laptop start, first write 40 ms later */
    tc_clock_t c;
    tc_clock_init(&c);
    tc_clock_set_length(&c, 2700);
    tc_clock_laptop_start(&c, 0);
    tc_clock_t from = flash_round_trip(&c, 40);
    CHECK(tc_clock_running(&from));
    check_short_record_is_untouched(&from);

    /* Tap, write at 999 ms: still the first write */
    tc_clock_init(&c);
    tc_clock_set_length(&c, 2700);
    tc_clock_tap(&c, 0);
    check_short_record_is_untouched((tc_clock_t[]){ flash_round_trip(&c, 999) });

    /* The record as the faulty boots wrote it back: paused, restored, not fresh, 40 ms */
    tc_clock_init(&c);
    tc_clock_restore_paused(&c, 40, 2700);
    check_short_record_is_untouched((tc_clock_t[]){ flash_round_trip(&c, 0) });

    /* Same with a brownout and the RTC snapshot, written 300 ms after the tap, as the source */
    tc_clock_init(&c);
    tc_clock_set_length(&c, 2700);
    tc_clock_tap(&c, 0);
    tc_snapshot_t s;
    tc_snapshot_encode(&c, 300, 1000000u, &s);
    tc_clock_init(&from);
    CHECK(tc_snapshot_decode(&s, 800, 1000000u, &from));
    tc_clock_t r;
    tc_clock_init(&r);
    tc_restore_t d = tc_restore_apply(&r, TC_RESET_BROWNOUT, &from, NULL);
    CHECK_EQ_INT(TC_RESTORE_RTC, d.source);
    CHECK(d.fresh);
    CHECK(tc_clock_auto_armed(&r));
}

/* From a full second on the record is a talk: paused and marked as before */
static void a_record_of_a_second_is_restored(void)
{
    tc_clock_t c;
    tc_clock_init(&c);
    tc_clock_set_length(&c, 2700);
    tc_clock_tap(&c, 0);
    tc_clock_t from = flash_round_trip(&c, TC_RESTORE_SHORT_MS);

    tc_clock_t r;
    tc_clock_init(&r);
    tc_restore_t d = tc_restore_apply(&r, TC_RESET_USB, NULL, &from);
    CHECK(!d.fresh);
    CHECK(r.restored);
    CHECK_EQ_INT(1, tc_clock_seconds(&r, 0));
    CHECK(!tc_clock_auto_armed(&r));
}

/* A clock that runs on from RTC memory keeps its time, however short (crash right after a start) */
static void a_short_clock_that_runs_on_keeps_running(void)
{
    tc_clock_t c;
    tc_clock_init(&c);
    tc_clock_set_length(&c, 2700);
    tc_clock_tap(&c, 0);
    tc_snapshot_t s;
    tc_snapshot_encode(&c, 300, 1000000u, &s);
    tc_clock_t from;
    tc_clock_init(&from);
    CHECK(tc_snapshot_decode(&s, 800, 1000000u, &from));

    tc_clock_t r;
    tc_clock_init(&r);
    tc_restore_t d = tc_restore_apply(&r, TC_RESET_CRASH, &from, NULL);
    CHECK(d.resume_running);
    CHECK(!d.fresh);
    CHECK(tc_clock_running(&r));
    CHECK(!tc_clock_auto_armed(&r));
}

int main(void)
{
    RUN(a_crash_software_or_usb_reset_resumes_from_rtc);
    RUN(a_brownout_or_unknown_reset_restores_paused);
    RUN(a_power_on_uses_only_the_flash_record);
    RUN(a_fresh_record_is_nothing_to_restore);
    RUN(a_fresh_rtc_record_wins_over_an_older_flash_record);
    RUN(a_re_armed_record_comes_back_armed);
    RUN(a_used_record_restores_the_clock);
    RUN(a_record_under_a_second_old_is_untouched);
    RUN(a_record_of_a_second_is_restored);
    RUN(a_short_clock_that_runs_on_keeps_running);
    return TEST_RESULT();
}
