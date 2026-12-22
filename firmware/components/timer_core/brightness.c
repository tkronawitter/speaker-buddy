#include "timer_core/brightness.h"

#include <stddef.h>

bool tc_brightness_valid(int32_t percent)
{
    return percent >= TC_BRIGHTNESS_MIN && percent <= TC_BRIGHTNESS_MAX;
}

uint8_t tc_brightness_from_store(bool read, uint8_t stored)
{
    return read && tc_brightness_valid(stored) ? stored : TC_BRIGHTNESS_DEFAULT;
}

void tc_brightness_store_init(tc_brightness_store_t *store, uint8_t start)
{
    if (store == NULL) {
        return;
    }
    store->stored = start;
    store->last = start;
    store->changed_ms = 0;
    store->failed = false;
    store->failed_ms = 0;
}

bool tc_brightness_save_due(tc_brightness_store_t *store, uint8_t in_use, uint32_t now_ms)
{
    if (store == NULL) {
        return false;
    }
    if (in_use != store->last) {
        store->last = in_use;
        store->changed_ms = now_ms;
        store->failed = false;
    }
    if (in_use == store->stored || (store->failed && now_ms - store->failed_ms < TC_BRIGHTNESS_RETRY_MS)) {
        return false;
    }
    /* After a failed write the 3 s are over already, also when the time since then wrapped */
    return store->failed || now_ms - store->changed_ms >= TC_BRIGHTNESS_SAVE_MS;
}

void tc_brightness_saved(tc_brightness_store_t *store, uint8_t written)
{
    if (store != NULL) {
        store->stored = written;
        store->failed = false;
    }
}

void tc_brightness_failed(tc_brightness_store_t *store, uint32_t now_ms)
{
    if (store != NULL) {
        /* A failed NVS write may still have stored the value, so nothing counts as stored any more */
        store->stored = 0;
        store->failed = true;
        store->failed_ms = now_ms;
    }
}
