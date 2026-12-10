/*
 * Clock snapshot that survives a chip reset (not a power cut): main.c keeps it in RTC memory
 * that the reset leaves alone and restores the clock from it at boot. Plain C, no ESP-IDF headers.
 */
#pragma once

#include <stdbool.h>
#include <stdint.h>

#include "timer_core/clock.h"

#ifdef __cplusplus
extern "C" {
#endif

/* Changes whenever the layout changes, so an old layout never decodes */
#define TC_SNAPSHOT_MAGIC 0x53425434u /* "SBT4": SBT3 (RTC time, restored mark, #74) plus fresh (#72) */

/*
 * The longest reset gap added back to a running clock (#74): a watchdog reset takes about 5 s plus
 * the boot. A longer gap, or an RTC time that went backwards, is not trusted and adds nothing.
 */
#define TC_SNAPSHOT_GAP_MAX_MS 30000u

typedef struct {
    uint32_t magic;
    uint32_t running;    /* 1 if the clock ran */
    uint32_t elapsed_ms; /* elapsed time at the moment of the snapshot */
    uint32_t length_s;   /* talk length L, 0 = unknown */
    uint32_t rtc_us_lo;  /* RTC timer at the moment of the snapshot, low and high word */
    uint32_t rtc_us_hi;
    uint32_t restored;   /* 1 if paused at a restored time not yet resumed: a second reset keeps the mark */
    uint32_t fresh;      /* 1 if never started or touched since power-on or a re-arm (#72) */
    uint32_t checksum;   /* over the fields above */
} tc_snapshot_t;

/*
 * The same record is kept in flash (#74, F3), written with rtc_us 0 and decoded with rtc_now_us 0,
 * so no gap is added: the time the power was gone is unknown.
 */

/* Records the clock as it stands at now_ms; rtc_us is the RTC timer, which a chip reset keeps. */
void tc_snapshot_encode(const tc_clock_t *clock, uint32_t now_ms, uint64_t rtc_us, tc_snapshot_t *out);

/*
 * Restores a clock from a snapshot, with now_ms as the new time base: a running clock goes on from
 * the recorded elapsed time plus the reset gap (rtc_now_us minus the recorded RTC time, if that is
 * between 0 and TC_SNAPSHOT_GAP_MAX_MS), a stopped one keeps its time and its restored mark. The
 * fresh flag comes back as recorded; the "auto start" hint does not (#72). Returns false and leaves
 * *clock untouched if the snapshot is missing or damaged.
 */
bool tc_snapshot_decode(const tc_snapshot_t *snapshot, uint32_t now_ms, uint64_t rtc_now_us, tc_clock_t *clock);

/* Makes a snapshot fail to decode, e.g. after a power-on that left random RTC contents. */
void tc_snapshot_clear(tc_snapshot_t *snapshot);

#ifdef __cplusplus
}
#endif
