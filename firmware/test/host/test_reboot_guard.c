#include "test.h"
#include "timer_core/reboot_guard.h"

static void a_power_on_with_random_memory_starts_at_zero(void)
{
    tc_reboot_guard_t g = { 0xDEADBEEFu, 7u, 0x0BADF00Du };
    CHECK(!tc_reboot_guard_boot(&g, false));
    CHECK_EQ_INT(0, g.crashes);

    /* Random memory followed by a crash counts as the first crash, not as 8 */
    tc_reboot_guard_t h = { 0xDEADBEEFu, 7u, 0x0BADF00Du };
    CHECK(!tc_reboot_guard_boot(&h, true));
    CHECK_EQ_INT(1, h.crashes);
}

static void the_third_crash_in_a_row_turns_the_watchdog_to_logging(void)
{
    tc_reboot_guard_t g = { 0 };
    CHECK(!tc_reboot_guard_boot(&g, false));
    CHECK(!tc_reboot_guard_boot(&g, true));
    CHECK(!tc_reboot_guard_boot(&g, true));
    CHECK(tc_reboot_guard_boot(&g, true));
    /* And stays there while the crashes go on */
    CHECK(tc_reboot_guard_boot(&g, true));
    CHECK_EQ_INT(3, g.crashes);
}

static void any_other_reset_starts_the_count_over(void)
{
    tc_reboot_guard_t g = { 0 };
    tc_reboot_guard_boot(&g, false);
    tc_reboot_guard_boot(&g, true);
    tc_reboot_guard_boot(&g, true);
    CHECK(!tc_reboot_guard_boot(&g, false));
    CHECK(!tc_reboot_guard_boot(&g, true));
    CHECK_EQ_INT(1, g.crashes);
}

static void a_minute_without_a_crash_starts_the_count_over_once(void)
{
    tc_reboot_guard_t g = { 0 };
    tc_reboot_guard_boot(&g, false);
    tc_reboot_guard_boot(&g, true);
    tc_reboot_guard_boot(&g, true);

    CHECK(!tc_reboot_guard_uptime(&g, TC_REBOOT_GUARD_STABLE_MS - 1u));
    CHECK_EQ_INT(2, g.crashes);
    CHECK(tc_reboot_guard_uptime(&g, TC_REBOOT_GUARD_STABLE_MS));
    CHECK_EQ_INT(0, g.crashes);
    CHECK(!tc_reboot_guard_uptime(&g, TC_REBOOT_GUARD_STABLE_MS + 1000u));

    /* Two more crashes are not yet the limit */
    CHECK(!tc_reboot_guard_boot(&g, true));
    CHECK(!tc_reboot_guard_boot(&g, true));
}

static void a_damaged_record_counts_as_zero(void)
{
    tc_reboot_guard_t g = { 0 };
    tc_reboot_guard_boot(&g, false);
    tc_reboot_guard_boot(&g, true);
    tc_reboot_guard_boot(&g, true);
    g.crashes ^= 4u;
    CHECK(!tc_reboot_guard_boot(&g, true));
    CHECK_EQ_INT(1, g.crashes);
    CHECK(!tc_reboot_guard_uptime(&g, 0u));
}

static void null_arguments_are_ignored(void)
{
    CHECK(!tc_reboot_guard_boot(NULL, true));
    CHECK(!tc_reboot_guard_uptime(NULL, TC_REBOOT_GUARD_STABLE_MS));
}

int main(void)
{
    RUN(a_power_on_with_random_memory_starts_at_zero);
    RUN(the_third_crash_in_a_row_turns_the_watchdog_to_logging);
    RUN(any_other_reset_starts_the_count_over);
    RUN(a_minute_without_a_crash_starts_the_count_over_once);
    RUN(a_damaged_record_counts_as_zero);
    RUN(null_arguments_are_ignored);
    return TEST_RESULT();
}
