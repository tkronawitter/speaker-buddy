/* Serial link to the laptop over the built-in USB Serial/JTAG port (S-01, S-02, D-04). */
#pragma once

#include <stdbool.h>
#include <stdint.h>

#include "timer_core/clock.h"
#include "timer_core/session.h"

/*
 * Installs the USB Serial/JTAG driver (console output then goes through it as well) and starts
 * the link task: it reads laptop lines into the session and sends the status line every second
 * and on every start, pause or reset. Clock and session are shared with the LVGL task, so the
 * link task touches them only under bsp_display_lock, except the session's version cadence fields,
 * which only it uses. With store_open it also keeps the clock
 * record in flash (#74, F3) and the brightness (#9), writing outside the lock; record_in_flash says
 * a clock record was found at boot, and session->brightness is the value that was read.
 */
void link_start(tc_clock_t *clock, tc_session_t *session, bool store_open, bool record_in_flash);
