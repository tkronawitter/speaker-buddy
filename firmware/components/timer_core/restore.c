#include "timer_core/restore.h"

#include <stddef.h>

bool tc_restore_expired(const tc_clock_t *clock, uint32_t uptime_ms)
{
    return clock != NULL && clock->restored && !clock->running && uptime_ms >= TC_RESTORE_DROP_MS;
}

tc_restore_t tc_restore_decide(tc_reset_class_t reason, bool rtc_valid, bool nvs_valid)
{
    tc_restore_t decision = { TC_RESTORE_NONE, false };
    bool chip_stayed_powered = reason == TC_RESET_CRASH || reason == TC_RESET_SOFTWARE || reason == TC_RESET_USB;
    bool rtc_usable = rtc_valid && reason != TC_RESET_POWERON;

    if (rtc_usable) {
        decision.source = TC_RESTORE_RTC;
        decision.resume_running = chip_stayed_powered;
    } else if (nvs_valid) {
        decision.source = TC_RESTORE_NVS;
        decision.resume_running = false;
    }
    return decision;
}
