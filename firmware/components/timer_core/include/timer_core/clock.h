/*
 * Talk clock of the timer: the timer owns the elapsed time t (L-03). Plain C without ESP-IDF
 * headers, so it builds for the host tests too. Time comes in as a millisecond tick from the
 * caller; unsigned wrap-around of the tick is handled.
 */
#pragma once

#include <stdbool.h>
#include <stdint.h>

#ifdef __cplusplus
extern "C" {
#endif

/* Offline the timer switches to overtime from 60:00 (D-06). */
#define TC_OFFLINE_OVERTIME_S 3600u

/* Slow blink in overtime: this long visible, then this long dark (B-07). */
#define TC_BLINK_HALF_PERIOD_MS 1000u

typedef struct {
    bool running;
    uint32_t accumulated_ms; /* time counted in earlier runs since the last reset */
    uint32_t started_ms;     /* tick at which the current run started */
    uint32_t length_s;       /* talk length L from the laptop, 0 = unknown */
    bool restored;           /* paused at a time restored after a reset, not yet resumed (#74) */
    uint32_t touches;        /* taps, long presses and laptop starts so far, so others can see a change */
    /*
     * Never started, touched or restored since power-on, or since a re-arm (#72): a long-press reset
     * to 0 or the drop of a restored time. Only a fresh clock obeys the laptop's start line.
     */
    bool fresh;
    bool auto_hint;          /* started by the laptop and not touched since: the "auto start" hint (#72) */
} tc_clock_t;

void tc_clock_init(tc_clock_t *clock);

/*
 * Short tap (D-03): starts the clock, or resumes it after a pause. No effect on the time while
 * running, but like every touch it ends "fresh" and clears the "auto start" hint.
 */
void tc_clock_tap(tc_clock_t *clock, uint32_t now_ms);

/*
 * Long press (D-03): pauses a running clock; on a stopped clock it resets t to 0, which re-arms
 * the laptop start (#72, user decision 1). Clears the "auto start" hint.
 */
void tc_clock_long_press(tc_clock_t *clock, uint32_t now_ms);

/*
 * True while the timer would obey the laptop's start line (#72), sent as "auto" in the status
 * line: fresh, stopped, at 0 and not restored.
 */
bool tc_clock_auto_armed(const tc_clock_t *clock);

/*
 * The laptop's start line {"v":1,"cmd":"start"} (#72). Accepted only while tc_clock_auto_armed:
 * the clock starts at 0, is no longer fresh, counts as a touch (so a clock record is written again
 * after "ended") and sets the "auto start" hint until the next touch; tc_view_compose limits how
 * long it shows (#205). Returns whether it started.
 */
bool tc_clock_laptop_start(tc_clock_t *clock, uint32_t now_ms);

/*
 * Drops a restored time nobody resumed (#74 B1 b): back to 0 and fresh, which re-arms the laptop
 * start (#72, user decision 1). Keeps L and the touch count.
 */
void tc_clock_drop_restored(tc_clock_t *clock);

/*
 * Puts the clock at a restored time, paused and marked as restored (#74): the speaker resumes it
 * with a tap or resets it with a long press, and either clears the mark.
 */
void tc_clock_restore_paused(tc_clock_t *clock, uint32_t elapsed_ms, uint32_t length_s);

bool tc_clock_running(const tc_clock_t *clock);

/* Elapsed whole seconds. */
uint32_t tc_clock_seconds(const tc_clock_t *clock, uint32_t now_ms);

/* Elapsed milliseconds. */
uint32_t tc_clock_elapsed_ms(const tc_clock_t *clock, uint32_t now_ms);

/*
 * Sets L in seconds from the laptop line {"v":1,"L":...}. 0 means unknown ({"v":1,"L":null}) and
 * turns overtime by L off. A long-press reset of the clock keeps L.
 */
void tc_clock_set_length(tc_clock_t *clock, uint32_t length_s);

/*
 * Overtime (orange, black digits, blinking): t > L whenever L is known (B-07, also offline per
 * D-04), and offline from 60:00 (D-06).
 */
bool tc_clock_overtime(const tc_clock_t *clock, uint32_t now_ms, bool online);

/* Blink phase for overtime: true in the visible half of each period. */
bool tc_blink_visible(uint32_t now_ms);

#ifdef __cplusplus
}
#endif
