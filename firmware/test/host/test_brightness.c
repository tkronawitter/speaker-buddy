#include "test.h"
#include "timer_core/brightness.h"

static void only_30_to_100_is_valid(void)
{
    CHECK(!tc_brightness_valid(29));
    CHECK(tc_brightness_valid(30));
    CHECK(tc_brightness_valid(TC_BRIGHTNESS_DEFAULT));
    CHECK(tc_brightness_valid(100));
    CHECK(!tc_brightness_valid(101));
    CHECK(!tc_brightness_valid(-1));
}

/* Nothing stored, unreadable or out of range: 80, never dark */
static void a_missing_or_bad_stored_value_gives_the_default(void)
{
    CHECK_EQ_INT(80, tc_brightness_from_store(false, 0));
    CHECK_EQ_INT(80, tc_brightness_from_store(false, 45));
    for (int value = 0; value <= 255; value++) {
        int expected = value >= 30 && value <= 100 ? value : 80;
        CHECK_EQ_INT(expected, tc_brightness_from_store(true, (uint8_t)value));
    }
}

static void several_quick_picks_cost_one_write(void)
{
    tc_brightness_store_t s;
    tc_brightness_store_init(&s, 80);
    static const uint8_t picks[] = { 100, 60, 45, 30 };
    int writes = 0;
    uint8_t in_use = 80;
    for (uint32_t now = 0; now < 60000; now += 50) {
        if (now >= 10000 && now < 14000 && now % 1000 == 0) {
            in_use = picks[(now - 10000) / 1000];
        }
        if (tc_brightness_save_due(&s, in_use, now)) {
            writes++;
            CHECK_EQ_INT(30, in_use);
            CHECK_EQ_INT(16000, now);
            tc_brightness_saved(&s, in_use);
        }
    }
    CHECK_EQ_INT(1, writes);
}

static void back_to_the_stored_value_writes_nothing(void)
{
    tc_brightness_store_t s;
    tc_brightness_store_init(&s, 60);
    for (uint32_t now = 0; now < 20000; now += 50) {
        uint8_t in_use = now >= 5000 && now < 7000 ? 100 : 60;
        CHECK(!tc_brightness_save_due(&s, in_use, now));
    }
}

static void a_failed_write_is_retried_after_a_second(void)
{
    tc_brightness_store_t s;
    tc_brightness_store_init(&s, 80);
    CHECK(!tc_brightness_save_due(&s, 45, 1000));
    CHECK(tc_brightness_save_due(&s, 45, 4000));
    tc_brightness_failed(&s, 4000);
    CHECK(!tc_brightness_save_due(&s, 45, 4999));
    CHECK(tc_brightness_save_due(&s, 45, 5000));
    /* A new pick after a failure waits its own 3 s */
    tc_brightness_failed(&s, 5000);
    CHECK(!tc_brightness_save_due(&s, 60, 7000));
    CHECK(!tc_brightness_save_due(&s, 60, 9999));
    CHECK(tc_brightness_save_due(&s, 60, 10000));
    tc_brightness_saved(&s, 60);
    CHECK(!tc_brightness_save_due(&s, 60, 20000));
}

/* The failed write may have stored 45 all the same, so going back to 80 has to be written */
static void back_to_the_old_value_after_a_failed_write_is_written(void)
{
    tc_brightness_store_t s;
    tc_brightness_store_init(&s, 80);
    CHECK(!tc_brightness_save_due(&s, 45, 1000));
    CHECK(tc_brightness_save_due(&s, 45, 4000));
    tc_brightness_failed(&s, 4000);
    CHECK(!tc_brightness_save_due(&s, 80, 4500));
    CHECK(tc_brightness_save_due(&s, 80, 7500));
    tc_brightness_saved(&s, 80);
    CHECK(!tc_brightness_save_due(&s, 80, 20000));
}

static void survives_the_millisecond_counter_wrapping(void)
{
    tc_brightness_store_t s;
    tc_brightness_store_init(&s, 80);
    uint32_t start = UINT32_MAX - 1000u;
    CHECK(!tc_brightness_save_due(&s, 45, start));
    CHECK(!tc_brightness_save_due(&s, 45, start + 2999u));
    CHECK(tc_brightness_save_due(&s, 45, start + 3000u));
}

static void null_arguments_are_ignored(void)
{
    tc_brightness_store_init(NULL, 80);
    CHECK(!tc_brightness_save_due(NULL, 45, 0));
    tc_brightness_saved(NULL, 45);
    tc_brightness_failed(NULL, 0);
}

int main(void)
{
    RUN(only_30_to_100_is_valid);
    RUN(a_missing_or_bad_stored_value_gives_the_default);
    RUN(several_quick_picks_cost_one_write);
    RUN(back_to_the_stored_value_writes_nothing);
    RUN(a_failed_write_is_retried_after_a_second);
    RUN(back_to_the_old_value_after_a_failed_write_is_written);
    RUN(survives_the_millisecond_counter_wrapping);
    RUN(null_arguments_are_ignored);
    return TEST_RESULT();
}
