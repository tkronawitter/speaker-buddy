#include "test.h"
#include "timer_core/restore.h"
#include "timer_core/snapshot.h"

/* An RTC time far from 0, so a wrong word order or truncation shows */
#define RTC_T0 (((uint64_t)7u << 32) + 1000000u)

static void a_running_clock_goes_on_after_the_restore(void)
{
    tc_clock_t c;
    tc_clock_init(&c);
    tc_clock_set_length(&c, 2700);
    tc_clock_tap(&c, 1000);
    tc_snapshot_t s;
    tc_snapshot_encode(&c, 66000, RTC_T0, &s); /* 65 s elapsed */

    tc_clock_t r;
    tc_clock_init(&r);
    CHECK(tc_snapshot_decode(&s, 800, RTC_T0, &r)); /* new boot, tick restarted, no gap measured */
    CHECK(tc_clock_running(&r));
    CHECK(!r.restored);
    CHECK_EQ_INT(65, tc_clock_seconds(&r, 800));
    CHECK_EQ_INT(75, tc_clock_seconds(&r, 10800));
    CHECK_EQ_INT(2700, r.length_s);
}

/* #74 S5: the seconds of a watchdog reset are added back to a running clock */
static void the_reset_gap_is_added_to_a_running_clock(void)
{
    tc_clock_t c;
    tc_clock_init(&c);
    tc_clock_tap(&c, 0);
    tc_snapshot_t s;
    tc_snapshot_encode(&c, 600000, RTC_T0, &s); /* 600 s */

    tc_clock_t r;
    tc_clock_init(&r);
    CHECK(tc_snapshot_decode(&s, 2500, RTC_T0 + 7500000u, &r)); /* 5 s hang plus 2.5 s boot */
    CHECK_EQ_INT(607, tc_clock_seconds(&r, 2500));
}

static void a_gap_beyond_the_cap_or_backwards_adds_nothing(void)
{
    tc_clock_t c;
    tc_clock_init(&c);
    tc_clock_tap(&c, 0);
    tc_snapshot_t s;
    tc_snapshot_encode(&c, 600000, RTC_T0, &s);

    tc_clock_t r;
    tc_clock_init(&r);
    CHECK(tc_snapshot_decode(&s, 0, RTC_T0 + (uint64_t)TC_SNAPSHOT_GAP_MAX_MS * 1000u, &r));
    CHECK_EQ_INT(630, tc_clock_seconds(&r, 0)); /* exactly the cap still counts */
    CHECK(tc_snapshot_decode(&s, 0, RTC_T0 + (uint64_t)TC_SNAPSHOT_GAP_MAX_MS * 1000u + 1000u, &r));
    CHECK_EQ_INT(600, tc_clock_seconds(&r, 0));
    CHECK(tc_snapshot_decode(&s, 0, RTC_T0 - 1u, &r));
    CHECK_EQ_INT(600, tc_clock_seconds(&r, 0));
    CHECK(tc_snapshot_decode(&s, 0, 0, &r)); /* RTC restarted from zero */
    CHECK_EQ_INT(600, tc_clock_seconds(&r, 0));
}

static void a_paused_clock_keeps_its_time(void)
{
    tc_clock_t c;
    tc_clock_init(&c);
    tc_clock_tap(&c, 0);
    tc_clock_long_press(&c, 42000); /* paused at 42 s */
    tc_snapshot_t s;
    tc_snapshot_encode(&c, 90000, RTC_T0, &s);

    tc_clock_t r;
    tc_clock_init(&r);
    CHECK(tc_snapshot_decode(&s, 500, RTC_T0 + 5000000u, &r)); /* no gap for a paused clock */
    CHECK(!tc_clock_running(&r));
    CHECK_EQ_INT(42, tc_clock_seconds(&r, 99999));
    CHECK_EQ_INT(0, r.length_s);
}

static void a_damaged_snapshot_is_rejected_and_leaves_the_clock(void)
{
    tc_clock_t c;
    tc_clock_init(&c);
    tc_clock_tap(&c, 0);
    tc_snapshot_t s;
    tc_snapshot_encode(&c, 5000, RTC_T0, &s);

    tc_snapshot_t bad = s;
    bad.elapsed_ms ^= 1u;
    tc_clock_t r;
    tc_clock_init(&r);
    CHECK(!tc_snapshot_decode(&bad, 0, RTC_T0, &r));
    CHECK(!tc_clock_running(&r));
    CHECK_EQ_INT(0, tc_clock_seconds(&r, 0));

    bad = s;
    bad.magic = 0x12345678u;
    CHECK(!tc_snapshot_decode(&bad, 0, RTC_T0, &r));
    bad = s;
    bad.running = 2u;
    bad.checksum = s.checksum;
    CHECK(!tc_snapshot_decode(&bad, 0, RTC_T0, &r));
    bad = s;
    bad.rtc_us_hi ^= 1u;
    CHECK(!tc_snapshot_decode(&bad, 0, RTC_T0, &r));
    bad = s;
    bad.restored = 1u;
    CHECK(!tc_snapshot_decode(&bad, 0, RTC_T0, &r));
    /* fresh is in the checksum (#72) */
    bad = s;
    bad.fresh ^= 1u;
    CHECK(!tc_snapshot_decode(&bad, 0, RTC_T0, &r));
}

/* Records of earlier layouts ("SBT1" before #74, "SBT2" of #99, "SBT3" before #72) do not decode */
static void an_old_layout_does_not_decode(void)
{
    tc_clock_t c;
    tc_clock_init(&c);
    tc_snapshot_t s;
    tc_snapshot_encode(&c, 0, RTC_T0, &s);
    tc_clock_t r;
    tc_clock_init(&r);
    s.magic = 0x53425431u;
    CHECK(!tc_snapshot_decode(&s, 0, RTC_T0, &r));
    s.magic = 0x53425432u;
    CHECK(!tc_snapshot_decode(&s, 0, RTC_T0, &r));
    s.magic = 0x53425433u;
    CHECK(!tc_snapshot_decode(&s, 0, RTC_T0, &r));
}

/* #74 (F2 review): a second reset while paused and marked brings the time back still marked */
static void the_restored_mark_survives_a_second_reset(void)
{
    tc_clock_t c;
    tc_clock_init(&c);
    tc_clock_restore_paused(&c, 2292000, 2700);
    tc_snapshot_t s;
    tc_snapshot_encode(&c, 5000, RTC_T0, &s);
    CHECK_EQ_INT(1, s.restored);

    tc_clock_t r;
    tc_clock_init(&r);
    CHECK(tc_snapshot_decode(&s, 0, RTC_T0 + 6000000u, &r));
    CHECK(r.restored);
    CHECK(!tc_clock_running(&r));
    CHECK_EQ_INT(2292, tc_clock_seconds(&r, 0));

    /* Resumed: the mark is gone from the next record */
    tc_clock_tap(&c, 6000);
    tc_snapshot_encode(&c, 7000, RTC_T0, &s);
    CHECK_EQ_INT(0, s.restored);
}

static void a_cleared_snapshot_never_decodes(void)
{
    tc_clock_t c;
    tc_clock_init(&c);
    tc_snapshot_t s;
    tc_snapshot_encode(&c, 0, RTC_T0, &s);
    tc_snapshot_clear(&s);
    tc_clock_t r;
    tc_clock_init(&r);
    CHECK(!tc_snapshot_decode(&s, 0, RTC_T0, &r));
}

static void random_memory_does_not_decode(void)
{
    /* What RTC memory may hold after a power-on: anything */
    tc_snapshot_t s = { 0xDEADBEEFu, 1u, 123456u, 2700u, 1u, 2u, 0u, 1u, 0x0BADF00Du };
    tc_clock_t r;
    tc_clock_init(&r);
    CHECK(!tc_snapshot_decode(&s, 0, RTC_T0, &r));
}

static void encoding_survives_a_tick_wrap(void)
{
    tc_clock_t c;
    tc_clock_init(&c);
    tc_clock_tap(&c, UINT32_MAX - 999u);
    tc_snapshot_t s;
    tc_snapshot_encode(&c, 2000, RTC_T0, &s); /* 3 s across the wrap */
    CHECK_EQ_INT(3000, s.elapsed_ms);
}

/* #72: fresh survives the round trip, and decode sets it either way on a pre-initialised clock */
static void the_fresh_flag_round_trips(void)
{
    tc_clock_t c;
    tc_clock_init(&c);
    tc_clock_set_length(&c, 2700);
    tc_snapshot_t s;
    tc_snapshot_encode(&c, 5000, RTC_T0, &s);
    CHECK_EQ_INT(1, s.fresh);
    tc_clock_t r;
    tc_clock_init(&r);
    r.fresh = false;
    r.auto_hint = true;
    CHECK(tc_snapshot_decode(&s, 0, RTC_T0, &r));
    CHECK(r.fresh);
    CHECK(!r.auto_hint);
    CHECK(tc_clock_auto_armed(&r));
    CHECK_EQ_INT(2700, r.length_s);

    /* Started by the laptop: not fresh, the hint is not carried */
    tc_clock_laptop_start(&c, 1000);
    tc_snapshot_encode(&c, 5000, RTC_T0, &s);
    CHECK_EQ_INT(0, s.fresh);
    tc_clock_init(&r);
    CHECK(tc_snapshot_decode(&s, 0, RTC_T0, &r));
    CHECK(!r.fresh);
    CHECK(!r.auto_hint);
    CHECK(tc_clock_running(&r));

    /* fresh above 1 is damage, even with a matching checksum */
    tc_snapshot_t bad = s;
    bad.fresh = 2u;
    CHECK(!tc_snapshot_decode(&bad, 0, RTC_T0, &r));
}

/*
 * #72 (fact check): an untouched board that comes back from a chip reset or brownout keeps L from
 * the snapshot, but its clock is not restored: no "restored" 00:00, still fresh for the laptop
 */
static void a_fresh_snapshot_restores_the_length_but_not_the_clock(void)
{
    tc_clock_t c;
    tc_clock_init(&c);
    tc_clock_set_length(&c, 2700);
    tc_snapshot_t s;
    tc_snapshot_encode(&c, 30000, RTC_T0, &s);

    const tc_reset_class_t reasons[] = { TC_RESET_BROWNOUT, TC_RESET_CRASH, TC_RESET_USB, TC_RESET_OTHER };
    for (unsigned i = 0; i < sizeof reasons / sizeof reasons[0]; i++) {
        tc_clock_t from;
        tc_clock_init(&from);
        CHECK(tc_snapshot_decode(&s, 800, RTC_T0 + 2000000u, &from));
        tc_clock_t r;
        tc_clock_init(&r);
        tc_restore_t d = tc_restore_apply(&r, reasons[i], &from, NULL);
        CHECK(d.fresh);
        CHECK_EQ_INT(2700, r.length_s);
        CHECK(!r.restored);
        CHECK(!tc_clock_running(&r));
        CHECK_EQ_INT(0, tc_clock_seconds(&r, 5000));
        CHECK(tc_clock_auto_armed(&r));
    }
}

static void null_arguments_are_ignored(void)
{
    tc_snapshot_t s;
    tc_clock_t c;
    tc_clock_init(&c);
    tc_snapshot_encode(NULL, 0, RTC_T0, &s);
    tc_snapshot_encode(&c, 0, RTC_T0, NULL);
    CHECK(!tc_snapshot_decode(NULL, 0, RTC_T0, &c));
    tc_snapshot_clear(NULL);
}

int main(void)
{
    RUN(a_running_clock_goes_on_after_the_restore);
    RUN(the_reset_gap_is_added_to_a_running_clock);
    RUN(a_gap_beyond_the_cap_or_backwards_adds_nothing);
    RUN(a_paused_clock_keeps_its_time);
    RUN(a_damaged_snapshot_is_rejected_and_leaves_the_clock);
    RUN(an_old_layout_does_not_decode);
    RUN(the_restored_mark_survives_a_second_reset);
    RUN(a_cleared_snapshot_never_decodes);
    RUN(random_memory_does_not_decode);
    RUN(encoding_survives_a_tick_wrap);
    RUN(the_fresh_flag_round_trips);
    RUN(a_fresh_snapshot_restores_the_length_but_not_the_clock);
    RUN(null_arguments_are_ignored);
    return TEST_RESULT();
}
