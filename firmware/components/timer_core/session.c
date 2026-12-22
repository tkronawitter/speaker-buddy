#include "timer_core/session.h"

#include <stddef.h>

#include "timer_core/brightness.h"

/* Neutral: black background, no deviation, as after an ended line */
static void clear_state(tc_session_t *session)
{
    session->color = TC_COLOR_BLACK;
    session->has_deviation = false;
    session->deviation_s = 0;
}

void tc_session_init(tc_session_t *session)
{
    if (session == NULL) {
        return;
    }
    session->received_any = false;
    session->last_rx_ms = 0;
    clear_state(session);
    session->starts = 0;
    session->has_state = false;
    session->brightness = TC_BRIGHTNESS_DEFAULT;
    session->sent_any = false;
    session->last_sent_ms = 0;
    session->last_run = false;
    session->last_t = 0;
    session->last_auto = false;
    session->version_sent_any = false;
    session->version_last_ms = 0;
}

bool tc_session_version_due(tc_session_t *session, uint32_t now_ms, bool came_online)
{
    if (session == NULL) {
        return false;
    }
    if (session->version_sent_any && !came_online && now_ms - session->version_last_ms < TC_VERSION_PERIOD_MS) {
        return false;
    }
    session->version_sent_any = true;
    session->version_last_ms = now_ms;
    return true;
}

void tc_session_apply(tc_session_t *session, const tc_line_t *line, tc_clock_t *clock, uint32_t now_ms)
{
    if (session == NULL || line == NULL || clock == NULL) {
        return;
    }
    /*
     * The first line after the link was lost starts from neutral: the colour and deviation of the
     * last session must not come back with a reconnect while the line is, say, the L that a
     * restarted laptop program sends before its first state (#73)
     */
    if (session->received_any && !tc_session_online(session, now_ms)) {
        clear_state(session);
        session->has_state = false;
    }

    switch (line->type) {
    case TC_LINE_STATE:
        session->color = line->color;
        session->has_deviation = line->has_deviation;
        session->deviation_s = line->deviation_s;
        session->has_state = true;
        break;
    case TC_LINE_LENGTH:
        tc_clock_set_length(clock, line->length_s);
        break;
    case TC_LINE_ENDED:
        clear_state(session);
        session->has_state = true;
        break;
    case TC_LINE_START:
        /* The timer decides: a used clock ignores it, but the line still counts as contact */
        (void)tc_clock_laptop_start(clock, now_ms);
        session->starts++;
        break;
    case TC_LINE_BRIGHTNESS:
        session->brightness = line->brightness;
        break;
    }
    session->received_any = true;
    session->last_rx_ms = now_ms;
}

bool tc_session_online(const tc_session_t *session, uint32_t now_ms)
{
    return session != NULL && session->received_any && (now_ms - session->last_rx_ms) < TC_LINK_TIMEOUT_MS;
}

void tc_session_link_state(const tc_session_t *session, uint32_t now_ms, tc_link_state_t *out)
{
    if (session == NULL || out == NULL) {
        return;
    }
    out->online = tc_session_online(session, now_ms);
    out->color = session->color;
    out->has_deviation = session->has_deviation;
    out->deviation_s = session->deviation_s;
}

bool tc_session_status_due(tc_session_t *session, const tc_clock_t *clock, uint32_t now_ms, uint32_t *t,
                           bool *run, bool *auto_start)
{
    if (session == NULL || clock == NULL || t == NULL || run == NULL || auto_start == NULL) {
        return false;
    }
    uint32_t now_t = tc_clock_seconds(clock, now_ms);
    bool now_run = tc_clock_running(clock);
    bool now_auto = tc_clock_auto_armed(clock);
    /*
     * A line on every change of t: while the clock runs, each line carries the next second, with no
     * repeat or skip from the poll jitter (#73). The period only matters while t stands still, as
     * the keepalive of a paused or reset clock. A reset (t back to 0) is a change as well
     */
    bool due = !session->sent_any
               || now_t != session->last_t
               || now_run != session->last_run
               || now_auto != session->last_auto
               || (now_ms - session->last_sent_ms) >= TC_STATUS_PERIOD_MS;
    if (!due) {
        return false;
    }
    session->sent_any = true;
    session->last_sent_ms = now_ms;
    session->last_run = now_run;
    session->last_t = now_t;
    session->last_auto = now_auto;
    *t = now_t;
    *run = now_run;
    *auto_start = now_auto;
    return true;
}
