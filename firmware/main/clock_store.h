/*
 * What the timer keeps in flash, in the NVS partition, namespace "sb": the clock record (#74, F3), one
 * tc_snapshot_t blob, key "clock", and the display brightness (#9), one byte, key "bright". Thin
 * ESP-IDF glue; when to write is decided in timer_core/persist and timer_core/brightness.
 */
#pragma once

#include <stdbool.h>
#include <stdint.h>

#include "timer_core/snapshot.h"

/*
 * Initialises NVS (a full or newer-format partition is erased and retried once, review S6) and
 * opens the namespace. Returns false when the board runs without persistence; logged.
 */
bool clock_store_open(void);

/* Reads the record; *present tells whether a blob of the right size was there. False without NVS */
bool clock_store_read(tc_snapshot_t *out, bool *present);

/* Writes and commits the record */
bool clock_store_write(const tc_snapshot_t *record);

/* Removes the record (a missing one counts as removed) and commits */
bool clock_store_erase(void);

/* Reads the stored brightness, unchecked; false if there is none or it cannot be read */
bool clock_store_read_brightness(uint8_t *percent);

/* Writes and commits the brightness */
bool clock_store_write_brightness(uint8_t percent);
