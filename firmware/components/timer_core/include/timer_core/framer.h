/*
 * Splits the bytes from the laptop into protocol lines (S-02): a line ends at '\n' and may be at most
 * TC_LINE_MAX_BYTES long including the '\n'; a longer one is dropped whole. Plain C, no ESP-IDF.
 */
#pragma once

#include <stdbool.h>
#include <stddef.h>
#include <stdint.h>

#include "timer_core/line.h"

#ifdef __cplusplus
extern "C" {
#endif

/*
 * A partial line older than this, with nothing more arriving, is discarded (#73): a laptop program
 * that dies mid-line would otherwise glue its fragment to the first line of the next program
 */
#define TC_FRAMER_IDLE_MS 500u

typedef struct {
    char buf[TC_LINE_MAX_BYTES]; /* the line so far, without the '\n' */
    size_t len;
    bool too_long;         /* the line passed the limit; drop it at its '\n' */
    uint32_t last_rx_ms;   /* when the last read with bytes returned */
} tc_framer_t;

void tc_framer_init(tc_framer_t *framer);

/* Records that a read returned bytes at now_ms; call it before pushing them */
void tc_framer_received(tc_framer_t *framer, uint32_t now_ms);

/*
 * Call after a read that returned no bytes. Discards a partial line when the last bytes came at
 * least TC_FRAMER_IDLE_MS ago and returns true then (the caller logs it). Only an empty read can
 * expire a line, so a stalled reader with the rest of the line already buffered never loses it.
 */
bool tc_framer_expire(tc_framer_t *framer, uint32_t now_ms);

/*
 * Feeds one byte. Returns true when ch ended a line within the limit, with *line and *len set to
 * it (without the '\n', a '\r' before it kept; valid until the next call). Lines may arrive split
 * across any number of reads.
 */
bool tc_framer_push(tc_framer_t *framer, char ch, const char **line, size_t *len);

#ifdef __cplusplus
}
#endif
