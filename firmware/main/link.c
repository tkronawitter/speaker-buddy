#include "link.h"

#include <stdbool.h>
#include <stddef.h>

#include "bsp/esp-bsp.h"
#include "driver/usb_serial_jtag.h"
#include "driver/usb_serial_jtag_vfs.h"
#include "esp_app_desc.h"
#include "esp_log.h"
#include "esp_task_wdt.h"
#include "freertos/FreeRTOS.h"
#include "freertos/task.h"
#include "clock_store.h"
#include "now_ms.h"
#include "timer_core/brightness.h"
#include "timer_core/framer.h"
#include "timer_core/line.h"
#include "timer_core/persist.h"
#include "timer_core/snapshot.h"

static const char *TAG = "link";

#define LINK_READ_TIMEOUT_MS 50
#define LINK_WRITE_TIMEOUT_MS 20
#define LINK_TASK_STACK 4096
#define LINK_TASK_PRIORITY 5

/*
 * A line for the laptop with a newline in front. Console logs share this port; the leading newline
 * guarantees the line starts on a line of its own even if it lands in the middle of a log line, and
 * the laptop drops the empty line and the log fragments. One write, so a log line cannot get between
 */
typedef struct {
    char text[TC_LINE_MAX_BYTES + 1];
} out_line_t;

/* Where the formatter writes the line, after the newline; sizeof line->text - 1 bytes of room */
static char *line_body(out_line_t *line)
{
    line->text[0] = '\n';
    return line->text + 1;
}

/* Sends a line of len bytes formatted into line_body; a formatter error (len <= 0) sends nothing */
static void write_line(const out_line_t *line, int len)
{
    if (len > 0) {
        usb_serial_jtag_write_bytes(line->text, (size_t)len + 1, pdMS_TO_TICKS(LINK_WRITE_TIMEOUT_MS));
    }
}

static tc_clock_t *s_clock;
static tc_session_t *s_session;

/* Incoming bytes become lines here; a line longer than the protocol limit is dropped */
static tc_framer_t s_framer;

/* Clock record in flash (#74, F3); link task only */
static bool s_store_open;
static tc_persist_t s_persist;
static uint32_t s_persist_failures;

/* Display brightness in flash (#9); link task only */
static tc_brightness_store_t s_brightness;
static uint32_t s_brightness_failures;

/*
 * The link task takes the display lock in slices (#74): a UI task that hangs with the lock held
 * must not hang this task as well. The link task feeds its own watchdog subscription between the
 * slices; the reset of a hung UI comes from the UI task's subscription after the TWDT timeout.
 */
#define LINK_LOCK_SLICE_MS 200
#define LINK_LOCK_WARN_PERIOD_MS 10000
#define LINK_LOCK_STATS_PERIOD_MS 60000

static uint32_t s_lock_misses;
static uint32_t s_lock_warned_ms;
static uint32_t s_lock_longest_ms;
static uint32_t s_lock_stats_ms;

/* Rate-limited: a hung UI would otherwise log at the link loop rate */
static void note_lock_miss(const char *what)
{
    s_lock_misses++;
    uint32_t now = now_ms();
    if (s_lock_misses == 1 || now - s_lock_warned_ms >= LINK_LOCK_WARN_PERIOD_MS) {
        ESP_LOGW(TAG, "display lock busy for %d ms, skipped: %s (%lu times so far)", LINK_LOCK_SLICE_MS, what,
                 (unsigned long)s_lock_misses);
        s_lock_warned_ms = now;
    }
}

/* One slice; records the longest wait for the bench (debug log once a minute) */
static bool lock_slice(void)
{
    uint32_t start = now_ms();
    bool locked = bsp_display_lock(LINK_LOCK_SLICE_MS);
    uint32_t waited = now_ms() - start;
    if (waited > s_lock_longest_ms) {
        s_lock_longest_ms = waited;
    }
    if (start - s_lock_stats_ms >= LINK_LOCK_STATS_PERIOD_MS) {
        ESP_LOGD(TAG, "longest display lock wait so far: %lu ms", (unsigned long)s_lock_longest_ms);
        s_lock_stats_ms = start;
    }
    return locked;
}

static void handle_line(const char *line, size_t len)
{
    tc_line_t parsed;
    if (!tc_line_parse(line, len, &parsed)) {
        return;
    }
    /* A parsed line is never dropped: a lost L would not come back until the next change */
    while (!lock_slice()) {
        note_lock_miss("nothing, the received line waits");
        esp_task_wdt_reset();
    }
    uint32_t previous_length = s_clock->length_s;
    /* A start line is obeyed exactly when the clock was armed (#72); read under the same lock */
    bool armed = tc_clock_auto_armed(s_clock);
    uint8_t previous_brightness = s_session->brightness;
    tc_session_apply(s_session, &parsed, s_clock, now_ms());
    uint32_t length = s_clock->length_s;
    if (parsed.type == TC_LINE_ENDED) {
        /* B1 a: the talk is over; its time must not come back after a power cut */
        tc_persist_ended(&s_persist, s_clock);
    }
    bsp_display_unlock();

    if (parsed.type == TC_LINE_LENGTH && length != previous_length) {
        if (length == 0) {
            ESP_LOGI(TAG, "talk length cleared (unknown)");
        } else {
            ESP_LOGI(TAG, "talk length L=%lu s", (unsigned long)length);
        }
    } else if (parsed.type == TC_LINE_ENDED) {
        ESP_LOGI(TAG, "slide show ended");
    } else if (parsed.type == TC_LINE_START) {
        ESP_LOGI(TAG, "%s", armed ? "start line: clock started by laptop"
                                : "start line ignored, clock not armed (started, touched or restored)");
    } else if (parsed.type == TC_LINE_BRIGHTNESS && parsed.brightness != previous_brightness) {
        /* The UI task sends it to the panel on its next tick (main.c) */
        ESP_LOGI(TAG, "brightness %u %%", (unsigned)parsed.brightness);
    }
}

/*
 * Logs link transitions once, so the console shows when the laptop came and went. Returns true
 * when the laptop has just come online.
 */
static bool log_online_change(void)
{
    static bool was_online;
    if (!lock_slice()) {
        note_lock_miss("online check");
        return false;
    }
    bool online = tc_session_online(s_session, now_ms());
    bsp_display_unlock();
    bool came_online = online && !was_online;
    if (online != was_online) {
        ESP_LOGI(TAG, "%s", online ? "laptop connected" : "laptop lost, running offline");
        was_online = online;
    }
    return came_online;
}

/*
 * Sends {"v":1,"fw":"..."} when the laptop comes online and every TC_VERSION_PERIOD_MS. The cadence
 * fields of the session are the link task's own, so no lock is needed for them
 */
static void send_version_if_due(bool came_online)
{
    if (!tc_session_version_due(s_session, now_ms(), came_online)) {
        return;
    }
    out_line_t line;
    write_line(&line, tc_line_format_version(line_body(&line), sizeof line.text - 1,
                                             esp_app_get_description()->version));
}

static void feed(const uint8_t *data, int count)
{
    for (int i = 0; i < count; i++) {
        const char *line;
        size_t len;
        if (tc_framer_push(&s_framer, (char)data[i], &line, &len)) {
            handle_line(line, len);
        }
    }
}

static void send_status_if_due(void)
{
    uint32_t t;
    bool run;
    bool auto_start;
    /* A skipped status is fine: the laptop sees a hung UI as a silent timer after 3 s (L6) */
    if (!lock_slice()) {
        note_lock_miss("status line");
        return;
    }
    bool due = tc_session_status_due(s_session, s_clock, now_ms(), &t, &run, &auto_start);
    uint8_t brightness = s_session->brightness;
    bsp_display_unlock();
    if (!due) {
        return;
    }

    out_line_t line;
    write_line(&line, tc_line_format_status(line_body(&line), sizeof line.text - 1, t, run, auto_start, brightness));
}

/*
 * Keeps the clock record in flash (#74, F3). The clock is copied under one lock slice, the flash
 * call runs outside the lock: an NVS write stalls both cores for a few ms (an erase of a sector
 * tens of ms), and the UI must not wait for it on top.
 */
static void persist_if_due(void)
{
    if (!s_store_open) {
        return;
    }
    if (!lock_slice()) {
        note_lock_miss("clock record");
        return;
    }
    uint32_t now = now_ms();
    tc_clock_t clock = *s_clock;
    tc_persist_action_t action = tc_persist_due(&s_persist, &clock, now);
    bsp_display_unlock();
    if (action == TC_PERSIST_NONE) {
        return;
    }

    bool ok;
    if (action == TC_PERSIST_WRITE) {
        tc_snapshot_t record;
        /* rtc_us 0: the record is read after a power cut, when no gap can be measured */
        tc_snapshot_encode(&clock, now, 0, &record);
        ok = clock_store_write(&record);
    } else {
        ok = clock_store_erase();
    }

    if (ok) {
        if (action == TC_PERSIST_ERASE) {
            ESP_LOGI(TAG, "clock record in flash cleared");
        } else if (!s_persist.known) {
            ESP_LOGI(TAG, "clock record in flash saved");
        }
        tc_persist_done(&s_persist, action, &clock, now);
        s_persist_failures = 0;
    } else {
        tc_persist_failed(&s_persist, now);
        s_persist_failures++;
        if (s_persist_failures == 1 || s_persist_failures % 60u == 0) {
            ESP_LOGW(TAG, "clock record %s in flash failed (%lu times in a row)",
                     action == TC_PERSIST_WRITE ? "write" : "erase", (unsigned long)s_persist_failures);
        }
    }
}

/* Keeps the brightness in flash (#9), written outside the lock like the clock record */
static void save_brightness_if_due(void)
{
    if (!s_store_open) {
        return;
    }
    if (!lock_slice()) {
        note_lock_miss("brightness");
        return;
    }
    uint8_t in_use = s_session->brightness;
    bsp_display_unlock();
    if (!tc_brightness_save_due(&s_brightness, in_use, now_ms())) {
        return;
    }

    if (clock_store_write_brightness(in_use)) {
        ESP_LOGI(TAG, "brightness %u %% saved", (unsigned)in_use);
        tc_brightness_saved(&s_brightness, in_use);
        s_brightness_failures = 0;
    } else {
        tc_brightness_failed(&s_brightness, now_ms());
        s_brightness_failures++;
        if (s_brightness_failures == 1 || s_brightness_failures % 60u == 0) {
            ESP_LOGW(TAG, "brightness write in flash failed (%lu times in a row)",
                     (unsigned long)s_brightness_failures);
        }
    }
}

static void link_task(void *arg)
{
    (void)arg;
    uint8_t rx[64];
    /* A link task that hangs (driver, lock) resets the board after the TWDT timeout */
    if (esp_task_wdt_add(NULL) != ESP_OK) {
        ESP_LOGE(TAG, "link task not on the task watchdog");
    }
    for (;;) {
        esp_task_wdt_reset();
        int count = usb_serial_jtag_read_bytes(rx, sizeof rx, pdMS_TO_TICKS(LINK_READ_TIMEOUT_MS));
        if (count > 0) {
            tc_framer_received(&s_framer, now_ms());
            feed(rx, count);
        } else if (tc_framer_expire(&s_framer, now_ms())) {
            ESP_LOGW(TAG, "partial line discarded after %u ms without bytes", (unsigned)TC_FRAMER_IDLE_MS);
        }
        bool came_online = log_online_change();
        send_status_if_due();
        send_version_if_due(came_online);
        persist_if_due();
        save_brightness_if_due();
    }
}

void link_start(tc_clock_t *clock, tc_session_t *session, bool store_open,
                bool record_in_flash)
{
    s_clock = clock;
    s_session = session;
    s_store_open = store_open;
    tc_persist_init(&s_persist, record_in_flash);
    tc_brightness_store_init(&s_brightness, session->brightness);
    tc_framer_init(&s_framer);

    usb_serial_jtag_driver_config_t config = USB_SERIAL_JTAG_DRIVER_CONFIG_DEFAULT();
    config.rx_buffer_size = 512;
    config.tx_buffer_size = 1024;
    ESP_ERROR_CHECK(usb_serial_jtag_driver_install(&config));
    /* Console output goes through the driver too, so logs and status lines do not collide */
    usb_serial_jtag_vfs_use_driver();

    if (xTaskCreate(link_task, "link", LINK_TASK_STACK, NULL, LINK_TASK_PRIORITY, NULL) != pdPASS) {
        ESP_LOGE(TAG, "link task not started");
        return;
    }
    ESP_LOGI(TAG, "serial link started");
}
