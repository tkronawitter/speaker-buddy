/*
 * Display brightness (#9): which values are allowed, and when the value in use goes to flash.
 * Plain C, no ESP-IDF headers; main/link.c does the writing.
 */
#pragma once

#include <stdbool.h>
#include <stdint.h>

#ifdef __cplusplus
extern "C" {
#endif

/* Percent. The lowest value stays readable and above the screensaver's level (main.c) */
#define TC_BRIGHTNESS_MIN 30
#define TC_BRIGHTNESS_MAX 100
#define TC_BRIGHTNESS_DEFAULT 80

/* Saved this long after the last change, so trying out the steps costs one flash write */
#define TC_BRIGHTNESS_SAVE_MS 3000u
#define TC_BRIGHTNESS_RETRY_MS 1000u

typedef struct {
    uint8_t stored; /* what a restart would bring back, 0 if not known (after a failed write) */
    uint8_t last;   /* the value at the last call, to see a change */
    uint32_t changed_ms;
    bool failed;
    uint32_t failed_ms;
} tc_brightness_store_t;

bool tc_brightness_valid(int32_t percent);

/* The value to start with: the stored one, or the default if none was read or it is out of range */
uint8_t tc_brightness_from_store(bool read, uint8_t stored);

/* start is what tc_brightness_from_store returned */
void tc_brightness_store_init(tc_brightness_store_t *store, uint8_t start);

/* True when the value in use has to be written now; call tc_brightness_saved or _failed after it */
bool tc_brightness_save_due(tc_brightness_store_t *store, uint8_t in_use, uint32_t now_ms);

void tc_brightness_saved(tc_brightness_store_t *store, uint8_t written);

/* The write failed: due again after TC_BRIGHTNESS_RETRY_MS */
void tc_brightness_failed(tc_brightness_store_t *store, uint32_t now_ms);

#ifdef __cplusplus
}
#endif
