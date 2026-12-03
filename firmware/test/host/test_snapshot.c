#include "test.h"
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
}

/* A record of the firmware before #74 (magic "SBT1") does not decode after the update */
static void an_old_layout_does_not_decode(void)
{
    tc_clock_t c;
    tc_clock_init(&c);
    tc_snapshot_t s;
    tc_snapshot_encode(&c, 0, RTC_T0, &s);
    s.magic = 0x53425431u;
    tc_clock_t r;
    tc_clock_init(&r);
    CHECK(!tc_snapshot_decode(&s, 0, RTC_T0, &r));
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
    tc_snapshot_t s = { 0xDEADBEEFu, 1u, 123456u, 2700u, 1u, 2u, 0x0BADF00Du };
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
    RUN(a_cleared_snapshot_never_decodes);
    RUN(random_memory_does_not_decode);
    RUN(encoding_survives_a_tick_wrap);
    RUN(null_arguments_are_ignored);
    return TEST_RESULT();
}
