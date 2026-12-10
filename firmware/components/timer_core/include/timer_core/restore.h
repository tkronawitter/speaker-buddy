/*
 * Where the clock comes back from after a reset, and whether it runs on (#74). Only a reset that
 * left the chip powered (crash, software, USB) resumes a running clock: the talk goes on with the
 * gap lost or added back. Anything that may have cut the power (brownout, power-on, unknown)
 * restores the time paused and marked, so nobody's talk resumes by itself after a pause the timer
 * cannot judge. main.c maps the ESP-IDF reset reason to a class; the rest is plain C.
 */
#pragma once

#include <stdbool.h>
#include <stdint.h>

#include "timer_core/clock.h"

#ifdef __cplusplus
extern "C" {
#endif

typedef enum {
    TC_RESET_POWERON,  /* power cut and back: RTC memory holds garbage */
    TC_RESET_BROWNOUT, /* supply dipped: RTC memory may hold the last snapshot */
    TC_RESET_CRASH,    /* task, interrupt or other watchdog, panic */
    TC_RESET_SOFTWARE, /* esp_restart */
    TC_RESET_USB,      /* reset over the USB Serial/JTAG port (flashing tool, DTR/RTS) */
    TC_RESET_OTHER,    /* unknown, external pin, deep sleep, anything newer */
} tc_reset_class_t;

typedef enum {
    TC_RESTORE_NONE, /* clean start at 0 */
    TC_RESTORE_RTC,  /* from the snapshot in RTC memory */
    TC_RESTORE_NVS,  /* from the record in flash */
} tc_restore_source_t;

typedef struct {
    tc_restore_source_t source;
    bool resume_running; /* true: the clock runs on if it ran; false: paused and marked restored */
    bool fresh;          /* tc_restore_apply: the record held a fresh clock, only L was taken (#72) */
} tc_restore_t;

/*
 * rtc_valid and nvs_valid say whether that record decoded. A power-on ignores RTC memory even if it
 * happens to decode. RTC is preferred over NVS: it is updated every 100 ms, the flash record only
 * every few seconds.
 */
tc_restore_t tc_restore_decide(tc_reset_class_t reason, bool rtc_valid, bool nvs_valid);

/*
 * Brings the clock back from the decoded records as tc_restore_decide picks them; from_rtc and
 * from_nvs are NULL when that record did not decode, clock is as tc_clock_init left it. A record
 * of a fresh clock (#72: never started or touched) is nothing to restore for the clock: it stays
 * fresh at 0, without the "restored" mark, and only keeps the talk length L from the record. A
 * newer fresh RTC record still wins over an older flash record. The same holds for a record with
 * less than TC_RESTORE_SHORT_MS on it that does not run on (#132): that is the write right after a
 * start, not a talk worth a paused 00:00.
 */
tc_restore_t tc_restore_apply(tc_clock_t *clock, tc_reset_class_t reason, const tc_clock_t *from_rtc,
                              const tc_clock_t *from_nvs);

/* A record that does not run on and holds less time than this counts as untouched (#132) */
#define TC_RESTORE_SHORT_MS 1000u

/* A restored time not resumed within this uptime is dropped (B1 b, user decision 6) */
#define TC_RESTORE_DROP_MS 180000u

/*
 * True when the clock still stands at a restored time (marked, not touched) at TC_RESTORE_DROP_MS
 * of uptime: a rehearsal left behind, not a talk that is waiting. The caller resets it to 0.
 */
bool tc_restore_expired(const tc_clock_t *clock, uint32_t uptime_ms);

#ifdef __cplusplus
}
#endif
