#include "timer_core/restore.h"

#include <stddef.h>

bool tc_restore_expired(const tc_clock_t *clock, uint32_t uptime_ms)
{
    return clock != NULL && clock->restored && !clock->running && uptime_ms >= TC_RESTORE_DROP_MS;
}

tc_restore_t tc_restore_decide(tc_reset_class_t reason, bool rtc_valid, bool nvs_valid)
{
    tc_restore_t decision = { TC_RESTORE_NONE, false, false };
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

tc_restore_t tc_restore_apply(tc_clock_t *clock, tc_reset_class_t reason, const tc_clock_t *from_rtc,
                              const tc_clock_t *from_nvs)
{
    if (clock == NULL) {
        return tc_restore_decide(reason, false, false);
    }
    tc_restore_t decision = tc_restore_decide(reason, from_rtc != NULL, from_nvs != NULL);
    if (decision.source == TC_RESTORE_NONE) {
        return decision;
    }
    const tc_clock_t *from = decision.source == TC_RESTORE_RTC ? from_rtc : from_nvs;
    /*
     * A record under a second old that will not run on is the first write right after a start, or
     * that record written back by an earlier boot (#132). Brought back it would show a paused 00:00
     * and block the laptop start, so it counts as untouched. A clock that runs on keeps its time.
     */
    bool runs_on = decision.resume_running && from->running;
    bool short_record = !runs_on && from->accumulated_ms < TC_RESTORE_SHORT_MS;
    if (tc_clock_auto_armed(from) || short_record) {
        /* Untouched board after a chip reset or brownout: no "restored" 00:00, but L stays */
        tc_clock_set_length(clock, from->length_s);
        decision.resume_running = false;
        decision.fresh = true;
    } else if (decision.resume_running) {
        *clock = *from;
    } else {
        /* Decoded with now as its time base, so accumulated_ms is the elapsed time either way */
        tc_clock_restore_paused(clock, from->accumulated_ms, from->length_s);
    }
    return decision;
}
