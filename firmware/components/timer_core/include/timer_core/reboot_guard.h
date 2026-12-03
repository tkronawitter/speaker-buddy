/*
 * Reboot-loop guard for the task watchdog (#74): main.c keeps the record in RTC memory, which a
 * watchdog or panic reset leaves alone, and counts the crash resets in a row. After the third one
 * the watchdog only logs instead of resetting, so a fault that hangs the UI at every boot cannot
 * keep the board in a reset loop on stage; the clock then at least runs and the console tells why.
 * A board that runs a minute without a crash, or any other reset (power-on, USB, brownout),
 * starts the count over. Plain C, no ESP-IDF headers.
 */
#pragma once

#include <stdbool.h>
#include <stdint.h>

#ifdef __cplusplus
extern "C" {
#endif

/* Changes whenever the layout changes, so an old layout never counts */
#define TC_REBOOT_GUARD_MAGIC 0x53424731u /* "SBG1" */

/* Crash resets in a row that switch the watchdog to logging only */
#define TC_REBOOT_GUARD_LIMIT 3u

/* Uptime after which a boot counts as stable and the count starts over */
#define TC_REBOOT_GUARD_STABLE_MS 60000u

typedef struct {
    uint32_t magic;
    uint32_t crashes; /* crash resets in a row, this boot included */
    uint32_t check;   /* ~(magic ^ crashes) */
} tc_reboot_guard_t;

/*
 * Called once at boot. crash_reset is true for a watchdog or panic reset. A missing or damaged
 * record (power-on leaves random RTC contents) counts as zero. Returns true when the watchdog
 * should only log from now on: the third crash reset in a row.
 */
bool tc_reboot_guard_boot(tc_reboot_guard_t *guard, bool crash_reset);

/*
 * Called with the uptime while the board runs; from TC_REBOOT_GUARD_STABLE_MS on, the count starts
 * over. Returns true the first time it clears a non-zero count, so the caller can log it once.
 */
bool tc_reboot_guard_uptime(tc_reboot_guard_t *guard, uint32_t uptime_ms);

#ifdef __cplusplus
}
#endif
