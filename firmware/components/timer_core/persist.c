#include "timer_core/persist.h"

#include <stddef.h>

void tc_persist_init(tc_persist_t *persist, bool record_in_flash)
{
    if (persist == NULL) {
        return;
    }
    persist->stored = record_in_flash;
    persist->known = false;
    persist->last_running = false;
    persist->last_elapsed_ms = 0;
    persist->last_length_s = 0;
    persist->last_restored = false;
    persist->last_write_ms = 0;
    persist->ended = false;
    persist->touches_at_end = 0;
    persist->failed = false;
    persist->failed_ms = 0;
}

/* Erase if a record is there, else nothing */
static tc_persist_action_t erase_if_stored(const tc_persist_t *persist)
{
    return persist->stored ? TC_PERSIST_ERASE : TC_PERSIST_NONE;
}

tc_persist_action_t tc_persist_due(tc_persist_t *persist, const tc_clock_t *clock, uint32_t now_ms)
{
    if (persist == NULL || clock == NULL) {
        return TC_PERSIST_NONE;
    }
    if (persist->failed && now_ms - persist->failed_ms < TC_PERSIST_RETRY_MS) {
        return TC_PERSIST_NONE;
    }

    /* B1 a: after "ended" only a touch brings the writes back */
    if (persist->ended) {
        if (clock->touches == persist->touches_at_end) {
            return erase_if_stored(persist);
        }
        persist->ended = false;
    }

    bool running = tc_clock_running(clock);
    uint32_t elapsed = tc_clock_elapsed_ms(clock, now_ms);
    if (!running && elapsed == 0) {
        return erase_if_stored(persist);
    }
    if (!persist->known) {
        return TC_PERSIST_WRITE;
    }

    bool changed = running != persist->last_running || clock->length_s != persist->last_length_s
                   || clock->restored != persist->last_restored || (!running && elapsed != persist->last_elapsed_ms);
    if (changed || (running && now_ms - persist->last_write_ms >= TC_PERSIST_PERIOD_MS)) {
        return TC_PERSIST_WRITE;
    }
    return TC_PERSIST_NONE;
}

void tc_persist_done(tc_persist_t *persist, tc_persist_action_t action, const tc_clock_t *clock, uint32_t now_ms)
{
    if (persist == NULL || clock == NULL) {
        return;
    }
    persist->failed = false;
    if (action == TC_PERSIST_WRITE) {
        persist->stored = true;
        persist->known = true;
        persist->last_running = tc_clock_running(clock);
        persist->last_elapsed_ms = tc_clock_elapsed_ms(clock, now_ms);
        persist->last_length_s = clock->length_s;
        persist->last_restored = clock->restored;
        persist->last_write_ms = now_ms;
    } else if (action == TC_PERSIST_ERASE) {
        persist->stored = false;
        persist->known = false;
    }
}

void tc_persist_failed(tc_persist_t *persist, uint32_t now_ms)
{
    if (persist != NULL) {
        persist->failed = true;
        persist->failed_ms = now_ms;
    }
}

void tc_persist_ended(tc_persist_t *persist, const tc_clock_t *clock)
{
    if (persist == NULL || clock == NULL) {
        return;
    }
    persist->ended = true;
    persist->touches_at_end = clock->touches;
}

tc_nvs_init_action_t tc_nvs_init_action(tc_nvs_init_result_t result, bool retried)
{
    if (result == TC_NVS_INIT_OK) {
        return TC_NVS_USE;
    }
    if (!retried && (result == TC_NVS_INIT_NO_FREE_PAGES || result == TC_NVS_INIT_NEW_VERSION)) {
        return TC_NVS_ERASE_AND_RETRY;
    }
    return TC_NVS_WITHOUT;
}
