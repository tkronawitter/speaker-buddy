/*
 * When the clock record in flash (#74, F3) is written or erased. The record lets a power cut
 * mid-talk come back as the paused time with the "restored" mark. It must not bring back a time
 * nobody wants (B1): after the laptop's "ended" it is erased and nothing is written until the
 * speaker taps or long-presses again or the laptop starts a fresh clock (#72, counted as a touch),
 * and a clock with nothing to keep (stopped at 0) has no record.
 * Writes happen on every change and every TC_PERSIST_PERIOD_MS while the clock runs (user decision
 * 1). Plain C; link.c does the flash calls outside the display lock.
 */
#pragma once

#include <stdbool.h>
#include <stdint.h>

#include "timer_core/clock.h"

#ifdef __cplusplus
extern "C" {
#endif

/* Write period while the clock runs: at most this much is lost to a power cut */
#define TC_PERSIST_PERIOD_MS 10000u

/* After a failed flash call, the next try waits this long */
#define TC_PERSIST_RETRY_MS 1000u

typedef enum {
    TC_PERSIST_NONE,
    TC_PERSIST_WRITE, /* write the clock as it stands */
    TC_PERSIST_ERASE, /* remove the record */
} tc_persist_action_t;

typedef struct {
    bool stored; /* a record is in flash, as far as this boot knows */
    bool known;  /* the last_* fields describe the record in flash */
    bool last_running;
    uint32_t last_elapsed_ms;
    uint32_t last_length_s;
    bool last_restored;
    uint32_t last_write_ms;
    bool ended; /* the laptop's slide show ended; no writes until the next touch */
    uint32_t touches_at_end;
    bool failed;
    uint32_t failed_ms;
} tc_persist_t;

/* record_in_flash: a record was found at boot (valid or not, it is erased if nothing is to keep) */
void tc_persist_init(tc_persist_t *persist, bool record_in_flash);

/* What to do now; call tc_persist_done or tc_persist_failed after doing it */
tc_persist_action_t tc_persist_due(tc_persist_t *persist, const tc_clock_t *clock, uint32_t now_ms);

/* The action succeeded; clock as it was passed to tc_persist_due */
void tc_persist_done(tc_persist_t *persist, tc_persist_action_t action, const tc_clock_t *clock, uint32_t now_ms);

/* The flash call failed: tried again after TC_PERSIST_RETRY_MS */
void tc_persist_failed(tc_persist_t *persist, uint32_t now_ms);

/* The laptop sent "ended" (B1 a): erase, then no writes until the next tap or long press */
void tc_persist_ended(tc_persist_t *persist, const tc_clock_t *clock);

typedef enum {
    TC_NVS_INIT_OK,
    TC_NVS_INIT_NO_FREE_PAGES,  /* ESP_ERR_NVS_NO_FREE_PAGES */
    TC_NVS_INIT_NEW_VERSION,    /* ESP_ERR_NVS_NEW_VERSION_FOUND */
    TC_NVS_INIT_OTHER_ERROR,
} tc_nvs_init_result_t;

typedef enum {
    TC_NVS_USE,              /* persistence on */
    TC_NVS_ERASE_AND_RETRY,  /* erase the partition, then init once more */
    TC_NVS_WITHOUT,          /* run without persistence (log it) */
} tc_nvs_init_action_t;

/*
 * Review S6: a full or newer-format partition is erased and the init retried once; any other
 * failure, or a failed retry, runs without persistence. A guard fault must not stop the clock.
 */
tc_nvs_init_action_t tc_nvs_init_action(tc_nvs_init_result_t result, bool retried);

#ifdef __cplusplus
}
#endif
