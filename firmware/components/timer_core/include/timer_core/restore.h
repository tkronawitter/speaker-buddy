/*
 * Where the clock comes back from after a reset, and whether it runs on (#74). Only a reset that
 * left the chip powered (crash, software, USB) resumes a running clock: the talk goes on with the
 * gap lost or added back. Anything that may have cut the power (brownout, power-on, unknown)
 * restores the time paused and marked, so nobody's talk resumes by itself after a pause the timer
 * cannot judge. main.c maps the ESP-IDF reset reason to a class; the rest is plain C.
 */
#pragma once

#include <stdbool.h>

#ifdef __cplusplus
extern "C" {
#endif

typedef enum {
    TC_RESET_POWERON,  /* power cut and back: RTC memory holds garbage */
    TC_RESET_BROWNOUT, /* supply dipped: RTC memory may hold the last snapshot */
    TC_RESET_CRASH,    /* task, interrupt or other watchdog, panic */
    TC_RESET_SOFTWARE, /* esp_restart */
    TC_RESET_USB,      /* reset over the USB Serial/JTAG port (flashing tool, DTR/RTS) */
    TC_RESET_OTHER,    /* unknown, external pin, deep sleep, anything newer */
} tc_reset_class_t;

typedef enum {
    TC_RESTORE_NONE, /* clean start at 0 */
    TC_RESTORE_RTC,  /* from the snapshot in RTC memory */
    TC_RESTORE_NVS,  /* from the record in flash */
} tc_restore_source_t;

typedef struct {
    tc_restore_source_t source;
    bool resume_running; /* true: the clock runs on if it ran; false: paused and marked restored */
} tc_restore_t;

/*
 * rtc_valid and nvs_valid say whether that record decoded. A power-on ignores RTC memory even if it
 * happens to decode. RTC is preferred over NVS: it is updated every 100 ms, the flash record only
 * every few seconds.
 */
tc_restore_t tc_restore_decide(tc_reset_class_t reason, bool rtc_valid, bool nvs_valid);

#ifdef __cplusplus
}
#endif
