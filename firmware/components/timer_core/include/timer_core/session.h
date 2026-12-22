/*
 * Link session with the laptop (S-02, D-04): applies received lines, decides online or offline,
 * and when to send the status line. Plain C, no ESP-IDF headers; main/link.c does the I/O.
 */
#pragma once

#include <stdbool.h>
#include <stdint.h>

#include "timer_core/clock.h"
#include "timer_core/line.h"
#include "timer_core/view.h"

#ifdef __cplusplus
extern "C" {
#endif

/* Without a valid laptop line for this long the link counts as lost (D-04) */
#define TC_LINK_TIMEOUT_MS 3000u
/* The status line goes out at least this often (S-02), and on every change of t, run or auto */
#define TC_STATUS_PERIOD_MS 1000u
/* The version line goes out this often too, so a laptop that sends nothing yet still learns it */
#define TC_VERSION_PERIOD_MS 10000u

typedef struct {
    bool received_any;
    uint32_t last_rx_ms;
    uint32_t color;
    bool has_deviation;
    int32_t deviation_s;
    /* Start lines so far, ignored ones too, so the screensaver sees a show start (#62) */
    uint32_t starts;
    /*
     * Colour and deviation came from a state or end line since boot or since the link came back.
     * False after the neutral reset of a reconnect until the laptop's state arrives, so the
     * screensaver does not take that reset for a change (#62)
     */
    bool has_state;
    /* Display brightness in percent (#9); belongs to the timer, so a lost link does not reset it */
    uint8_t brightness;

    bool sent_any;
    uint32_t last_sent_ms;
    bool last_run;
    uint32_t last_t;
    bool last_auto;

    /*
     * Version line cadence: set by tc_session_init before the link task starts, then read and
     * written by the link task only, outside the display lock. No other task may re-init or copy
     * the session while it runs
     */
    bool version_sent_any;
    uint32_t version_last_ms;
} tc_session_t;

/* Brightness starts at the default; main.c puts the stored value in before the link starts */
void tc_session_init(tc_session_t *session);

/*
 * Applies a valid laptop line: state lines set colour and deviation, length lines set L on the
 * clock, the end line returns the display to neutral, and the start line starts a fresh clock
 * (#72, tc_clock_laptop_start; ignored otherwise), and the brightness line sets only the
 * brightness (#9). Every valid line counts as contact, an ignored
 * start line too. The first line after the link was lost starts from neutral, so an old colour
 * never returns with it.
 */
void tc_session_apply(tc_session_t *session, const tc_line_t *line, tc_clock_t *clock, uint32_t now_ms);

/* True while the last valid line is less than TC_LINK_TIMEOUT_MS old */
bool tc_session_online(const tc_session_t *session, uint32_t now_ms);

/* Link state for tc_view_compose */
void tc_session_link_state(const tc_session_t *session, uint32_t now_ms, tc_link_state_t *out);

/*
 * True when a status line is due: none sent yet, t changed (each running second, or a reset), the
 * clock started or stopped, auto changed (#72: a reset by touch re-arms the laptop start and must
 * reach the laptop at once), or the period elapsed with t unchanged (keepalive while paused). A new
 * brightness alone is not a reason: while the clock runs every line carries the next second. On
 * true, *t, *run and *auto_start hold the values to send and are recorded as sent.
 */
bool tc_session_status_due(tc_session_t *session, const tc_clock_t *clock, uint32_t now_ms, uint32_t *t,
                           bool *run, bool *auto_start);

/*
 * True when the version line {"v":1,"fw":"..."} is due: none sent yet, the laptop has just come
 * online, or TC_VERSION_PERIOD_MS passed since the last one. On true it counts as sent at now_ms.
 */
bool tc_session_version_due(tc_session_t *session, uint32_t now_ms, bool came_online);

#ifdef __cplusplus
}
#endif
