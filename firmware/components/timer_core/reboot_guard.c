#include "timer_core/reboot_guard.h"

#include <stddef.h>

static void store(tc_reboot_guard_t *guard, uint32_t crashes)
{
    guard->magic = TC_REBOOT_GUARD_MAGIC;
    guard->crashes = crashes;
    guard->check = ~(TC_REBOOT_GUARD_MAGIC ^ crashes);
}

static uint32_t crashes_of(const tc_reboot_guard_t *guard)
{
    if (guard->magic != TC_REBOOT_GUARD_MAGIC || guard->check != ~(guard->magic ^ guard->crashes)) {
        return 0;
    }
    return guard->crashes;
}

bool tc_reboot_guard_boot(tc_reboot_guard_t *guard, bool crash_reset)
{
    if (guard == NULL) {
        return false;
    }
    uint32_t crashes = crash_reset ? crashes_of(guard) : 0u;
    /* Saturates at the limit: a board that keeps crashing in log-only mode stays there */
    if (crash_reset && crashes < TC_REBOOT_GUARD_LIMIT) {
        crashes++;
    }
    store(guard, crashes);
    return crashes >= TC_REBOOT_GUARD_LIMIT;
}

bool tc_reboot_guard_uptime(tc_reboot_guard_t *guard, uint32_t uptime_ms)
{
    if (guard == NULL || uptime_ms < TC_REBOOT_GUARD_STABLE_MS || crashes_of(guard) == 0u) {
        return false;
    }
    store(guard, 0u);
    return true;
}
