/* Speaker Buddy firmware: the timer owns the elapsed time and runs on its own without a laptop. */
#include "bsp/esp-bsp.h"
#include "clock_store.h"
#include "esp_app_desc.h"
#include "esp_attr.h"
#include "esp_log.h"
#include "esp_rtc_time.h"
#include "esp_system.h"
#include "esp_task_wdt.h"
#include "freertos/FreeRTOS.h"
#include "freertos/task.h"
#include "input.h"
#include "link.h"
#include "lvgl.h"
#include "now_ms.h"
#include "saver.h"
#include "startup.h"
#include "timer_core/brightness.h"
#include "timer_core/clock.h"
#include "timer_core/idle.h"
#include "timer_core/reboot_guard.h"
#include "timer_core/restore.h"
#include "timer_core/session.h"
#include "timer_core/snapshot.h"
#include "timer_core/splash.h"
#include "timer_core/view.h"
#include "ui.h"

static const char *TAG = "speaker_buddy";

#define UI_PERIOD_MS 100

/* Panel brightness in percent while the screensaver shows (#62, owner decision 3) */
#define SAVER_BRIGHTNESS 20
_Static_assert(SAVER_BRIGHTNESS < TC_BRIGHTNESS_MIN, "the screensaver must stay darker than the timer");

/*
 * The panel has no reset GPIO, and the BSP never drives the TCA9554 IO expander that carries the
 * board's reset and power control lines. After a chip reset the panel can stay black and ignore
 * every command, software reset included; pulsing these lines recovers it. So pulse them before
 * every panel init, as Waveshare's own examples do (pins 0, 1, 2 and 6 low for 20 ms, then high).
 */
#define PANEL_RESET_PINS (IO_EXPANDER_PIN_NUM_0 | IO_EXPANDER_PIN_NUM_1 | IO_EXPANDER_PIN_NUM_2 | IO_EXPANDER_PIN_NUM_6)
#define PANEL_RESET_LOW_MS 20
#define PANEL_RESET_SETTLE_MS 150
#define PANEL_RELEASE_TRIES 3
#define PANEL_RELEASE_RETRY_MS 10

/*
 * Clock and session are shared by the LVGL task (UI timer, input events) and the link task.
 * The LVGL lock guards both: LVGL callbacks run with it held, the link task takes it.
 */
static tc_clock_t s_clock;
static tc_session_t s_session;
/* Startup screen state, only touched in the LVGL task */
static tc_splash_t s_splash;
static bool s_splash_shown = true;
/* Screensaver state (#62), only touched in the LVGL task */
static tc_idle_t s_idle;
static bool s_saver_shown;
/* What the panel was last set to (#9), only touched in the LVGL task once it runs */
static uint8_t s_panel_brightness;

/*
 * Clock snapshot in RTC memory, which a watchdog, panic, software or USB reset (rst 0x15) leaves
 * alone but a power cut does not; a replug is a power cut (#133). Written on every UI tick, so a
 * tap, long press or new L is in it within 100 ms.
 */
RTC_NOINIT_ATTR static tc_snapshot_t s_snapshot;

/*
 * Counts watchdog and panic resets in a row in RTC memory (#74); after the third one the watchdog
 * only logs, so a fault that hangs the UI at every boot cannot keep the board in a reset loop.
 */
RTC_NOINIT_ATTR static tc_reboot_guard_t s_reboot_guard;

#if CONFIG_SPEAKER_BUDDY_BENCH_HANG
/*
 * Bench build only (#74): the UI hangs once per power-on, 60 s after the clock first runs in that
 * boot, with the display lock held and without feeding the watchdog, so the bench sees the watchdog
 * reset and the restored clock. The flag in RTC memory keeps the restored talk from hanging again.
 * tools/check-image fails a release image that contains speaker_buddy_bench_hang.
 */
#define BENCH_HANG_AFTER_MS 60000u
#define BENCH_HANG_DONE 0x53424248u /* "SBBH" */

RTC_NOINIT_ATTR static uint32_t s_bench_hang_done;

__attribute__((noinline, used)) void speaker_buddy_bench_hang(void)
{
    s_bench_hang_done = BENCH_HANG_DONE;
    ESP_LOGW(TAG, "bench: hanging the UI now, the task watchdog should reset the board");
    for (;;) {
    }
}

static void bench_hang_if_due(uint32_t now)
{
    static bool started;
    static uint32_t started_ms;
    if (s_bench_hang_done == BENCH_HANG_DONE || !tc_clock_running(&s_clock)) {
        return;
    }
    if (!started) {
        started = true;
        started_ms = now;
        ESP_LOGW(TAG, "bench: the UI hangs in %u s", (unsigned)(BENCH_HANG_AFTER_MS / 1000u));
        return;
    }
    if (now - started_ms >= BENCH_HANG_AFTER_MS) {
        speaker_buddy_bench_hang();
    }
}

static void bench_hang_init(void)
{
    esp_reset_reason_t reason = esp_reset_reason();
    if (reason == ESP_RST_POWERON || reason == ESP_RST_BROWNOUT || reason == ESP_RST_UNKNOWN) {
        s_bench_hang_done = 0;
    }
    ESP_LOGW(TAG, "bench build: %s", s_bench_hang_done == BENCH_HANG_DONE ? "hang done since power-on"
                                                                         : "the UI hangs 60 s after the first tap");
}
#endif

/* The timer view as it stands now */
static void render_timer(uint32_t now)
{
    tc_link_state_t link;
    tc_view_t view;
    tc_session_link_state(&s_session, now, &link);
    tc_view_compose(&s_clock, now, &link, &view);
    ui_render(&view);
}

/*
 * Sends the brightness to the panel if it changed (#9): the session's value, or the dimmed one under
 * the screensaver. Lock held; the panel command shares the bus with the LVGL flush
 */
static void apply_brightness(void)
{
    uint8_t wanted = s_saver_shown ? SAVER_BRIGHTNESS : s_session.brightness;
    if (wanted != s_panel_brightness) {
        bsp_display_brightness_set(wanted);
        s_panel_brightness = wanted;
    }
}

static void set_saver(bool on)
{
    saver_show(on);
    s_saver_shown = on;
    apply_brightness();
    ESP_LOGI(TAG, "screensaver %s", on ? "on" : "off");
}

/*
 * A touch on the screensaver (LVGL task, lock held): it ends, and the timer is drawn at once so
 * the time under it is current; the touch itself stops at the screensaver (owner decision 6)
 */
static void on_saver_touch(void)
{
    uint32_t now = now_ms();
    tc_idle_wake(&s_idle, now);
    set_saver(false);
    render_timer(now);
}

static void on_ui_tick(lv_timer_t *timer)
{
    (void)timer;
    /*
     * The UI task (LVGL) is on the task watchdog from its first tick on: a UI that hangs, with or
     * without the display lock, resets the board after the TWDT timeout, and the clock comes back
     * from the snapshot below.
     */
    static bool on_watchdog;
    if (!on_watchdog) {
        on_watchdog = true;
        if (esp_task_wdt_add(NULL) != ESP_OK) {
            ESP_LOGE(TAG, "UI task not on the task watchdog");
        }
    }
    esp_task_wdt_reset();

    uint32_t now = now_ms();
    if (tc_reboot_guard_uptime(&s_reboot_guard, now)) {
        ESP_LOGI(TAG, "running for a minute, watchdog reset count cleared");
    }
    /*
     * B1 b: a restored time nobody resumed is a leftover, not a waiting talk; the record goes too.
     * The clock is fresh again, so the laptop may start it (#72, user decision 1)
     */
    if (tc_restore_expired(&s_clock, now)) {
        tc_clock_drop_restored(&s_clock);
        ESP_LOGW(TAG, "restored time not resumed within %u s, dropped", (unsigned)(TC_RESTORE_DROP_MS / 1000u));
    }
    bool splash = tc_splash_visible(&s_splash, now, tc_clock_running(&s_clock));
    if (splash != s_splash_shown) {
        startup_set_visible(splash);
        s_splash_shown = splash;
    }

    /*
     * While the screensaver shows, the timer under it is not drawn: an overtime blink would
     * otherwise redraw the whole screen every second. It catches up on the first tick after.
     */
    bool saver = tc_idle_update(&s_idle, now, &s_clock, &s_session, splash);
    if (saver != s_saver_shown) {
        set_saver(saver);
    }
    apply_brightness();
    if (saver) {
        saver_move(now - s_idle.active_ms);
    } else {
        render_timer(now);
    }

    tc_snapshot_encode(&s_clock, now, esp_rtc_get_time_us(), &s_snapshot);
#if CONFIG_SPEAKER_BUDDY_BENCH_HANG
    bench_hang_if_due(now);
#endif
}

/*
 * Returns false if the pulse failed: the low phase failed, or the lines could not be released,
 * which leaves the panel held in reset (#138), so the caller pulses once more. A missing expander
 * aborts in bsp_io_expander_init with CONFIG_BSP_ERROR_CHECK; the NULL check covers it without
 */
static bool pulse_panel_reset(void)
{
    esp_io_expander_handle_t expander = bsp_io_expander_init();
    if (expander == NULL
        || esp_io_expander_set_dir(expander, PANEL_RESET_PINS, IO_EXPANDER_OUTPUT) != ESP_OK
        || esp_io_expander_set_level(expander, PANEL_RESET_PINS, 0) != ESP_OK) {
        return false;
    }
    vTaskDelay(pdMS_TO_TICKS(PANEL_RESET_LOW_MS));

    /* Lines left low would hold the panel in reset, so the release gets a few tries */
    bool released = false;
    for (int attempt = 0; attempt < PANEL_RELEASE_TRIES && !released; attempt++) {
        if (attempt > 0) {
            vTaskDelay(pdMS_TO_TICKS(PANEL_RELEASE_RETRY_MS));
        }
        released = esp_io_expander_set_level(expander, PANEL_RESET_PINS, 1) == ESP_OK;
    }
    if (!released) {
        ESP_LOGE(TAG, "panel reset release via IO expander failed %d times", PANEL_RELEASE_TRIES);
    }
    vTaskDelay(pdMS_TO_TICKS(PANEL_RESET_SETTLE_MS));
    return released;
}

static void reset_panel(void)
{
    if (!pulse_panel_reset()) {
        ESP_LOGW(TAG, "panel reset via IO expander failed, trying once more");
        if (!pulse_panel_reset()) {
            ESP_LOGE(TAG, "panel reset via IO expander failed");
        }
    }
}

/* The ESP-IDF reset reason as timer_core's restore decision sees it */
static tc_reset_class_t reset_class(esp_reset_reason_t reason)
{
    switch (reason) {
    case ESP_RST_POWERON:
        return TC_RESET_POWERON;
    case ESP_RST_BROWNOUT:
        return TC_RESET_BROWNOUT;
    case ESP_RST_TASK_WDT:
    case ESP_RST_INT_WDT:
    case ESP_RST_WDT:
    case ESP_RST_PANIC:
        return TC_RESET_CRASH;
    case ESP_RST_SW:
        return TC_RESET_SOFTWARE;
    case ESP_RST_USB:
        return TC_RESET_USB;
    default:
        return TC_RESET_OTHER;
    }
}

/*
 * After a reset that left the chip powered (crash, software, USB) the talk goes on: the clock comes
 * back from the RTC snapshot, running if it ran, with the reset gap added back (#133: a USB reset
 * keeps RTC memory on this board; a replug is a power cut). After a reset that may have cut the
 * power the time comes back paused with the "restored" mark (#74, tc_restore_decide), from RTC
 * memory if it held on, else from the record in flash. A record of a fresh clock (#72), or one
 * under a second old that does not run on (#132), only brings back L: the clock stays fresh at 0,
 * unmarked. Returns whether a flash record was there, so the persistence can erase one that is not
 * wanted.
 */
static bool restore_clock(bool store_open)
{
    esp_reset_reason_t reason = esp_reset_reason();
    uint32_t now = now_ms();
    tc_clock_t from_rtc;
    tc_clock_init(&from_rtc);
    bool rtc_valid = tc_snapshot_decode(&s_snapshot, now, esp_rtc_get_time_us(), &from_rtc);

    tc_snapshot_t record;
    bool record_present = false;
    tc_clock_t from_flash;
    tc_clock_init(&from_flash);
    /* rtc_now 0: no gap for a flash record, the time without power is unknown */
    bool flash_valid = store_open && clock_store_read(&record, &record_present) && record_present
                       && tc_snapshot_decode(&record, now, 0, &from_flash);

    tc_restore_t decision = tc_restore_apply(&s_clock, reset_class(reason), rtc_valid ? &from_rtc : NULL,
                                             flash_valid ? &from_flash : NULL);
    if (decision.fresh) {
        ESP_LOGI(TAG, "clock unused or under 1 s before the reset (reason %d), nothing to restore, L=%lu s kept",
                 (int)reason, (unsigned long)s_clock.length_s);
    } else if (decision.source != TC_RESTORE_NONE) {
        ESP_LOGW(TAG, "clock restored from %s after reset (reason %d): t=%lu s, %s, L=%lu s",
                 decision.source == TC_RESTORE_RTC ? "RTC memory" : "flash", (int)reason,
                 (unsigned long)tc_clock_seconds(&s_clock, now),
                 tc_clock_running(&s_clock) ? "running" : (s_clock.restored ? "paused, marked restored" : "stopped"),
                 (unsigned long)s_clock.length_s);
    } else {
        tc_snapshot_clear(&s_snapshot);
    }
    return record_present;
}

/*
 * The task watchdog panics on a hung task (CONFIG_ESP_TASK_WDT_PANIC). After the third watchdog or
 * panic reset in a row it is switched to logging only, with the same timeout and idle checks.
 */
static void guard_reboot_loop(void)
{
    esp_reset_reason_t reason = esp_reset_reason();
    if (!tc_reboot_guard_boot(&s_reboot_guard, reset_class(reason) == TC_RESET_CRASH)) {
        return;
    }

    esp_task_wdt_config_t config = {
        .timeout_ms = CONFIG_ESP_TASK_WDT_TIMEOUT_S * 1000,
        .idle_core_mask = 0,
        .trigger_panic = false,
    };
#if CONFIG_ESP_TASK_WDT_CHECK_IDLE_TASK_CPU0
    config.idle_core_mask |= 1u << 0;
#endif
#if CONFIG_ESP_TASK_WDT_CHECK_IDLE_TASK_CPU1
    config.idle_core_mask |= 1u << 1;
#endif
    if (esp_task_wdt_reconfigure(&config) == ESP_OK) {
        ESP_LOGE(TAG, "%u watchdog resets in a row (reason %d): the watchdog only logs until the next power-on",
                 (unsigned)TC_REBOOT_GUARD_LIMIT, (int)reason);
    } else {
        ESP_LOGE(TAG, "%u watchdog resets in a row, switching the watchdog to logging failed",
                 (unsigned)TC_REBOOT_GUARD_LIMIT);
    }
}

void app_main(void)
{
    guard_reboot_loop();
#if CONFIG_SPEAKER_BUDDY_BENCH_HANG
    bench_hang_init();
#endif
    tc_clock_init(&s_clock);
    tc_session_init(&s_session);
    bool store_open = clock_store_open();
    bool record_in_flash = restore_clock(store_open);
    uint8_t stored = 0;
    bool brightness_read = clock_store_read_brightness(&stored);
    s_session.brightness = tc_brightness_from_store(brightness_read, stored);
    ESP_LOGI(TAG, "brightness %u %%, %s", (unsigned)s_session.brightness,
             !brightness_read ? "default, none stored"
                              : (tc_brightness_valid(stored) ? "from flash" : "default, stored value out of range"));

    reset_panel();

    lv_display_t *disp = bsp_display_start();
    /*
     * With CONFIG_BSP_ERROR_CHECK (the BSP default, on here) a failing display start aborts inside
     * the BSP and the board reboots, the panic on this port saying why; NULL comes back only with
     * that check off. The link is not started without a display: it shares the LVGL lock, which may
     * not exist then (#138)
     */
    if (disp == NULL) {
        ESP_LOGE(TAG, "display start failed");
        return;
    }

    /* Panel IO is shared with the LVGL flush: every panel command and LVGL call goes under the lock */
    bsp_display_lock(0);
    apply_brightness();
    bsp_display_rotate(disp, LV_DISPLAY_ROTATION_90);
    ui_create();
    startup_create(esp_app_get_description()->version);
    saver_create(on_saver_touch);
    tc_splash_init(&s_splash, now_ms());
    /* The idle time counts from the boot (owner decision 11) */
    tc_idle_init(&s_idle, now_ms());
    input_attach(lv_screen_active(), bsp_display_get_input_dev(), &s_clock);
    lv_timer_create(on_ui_tick, UI_PERIOD_MS, NULL);
    bsp_display_unlock();

    link_start(&s_clock, &s_session, store_open, record_in_flash);
    ESP_LOGI(TAG, "Speaker Buddy %s ready, tap to start", esp_app_get_description()->version);
}
