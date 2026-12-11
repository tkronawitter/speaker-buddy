#include "saver.h"

#include "logo.h"
#include "lvgl.h"
#include "timer_core/idle.h"

static lv_obj_t *s_root;
static lv_obj_t *s_logo;
static saver_wake_cb_t s_on_wake;
static bool s_on;
/* A finger is down on the screensaver layer: it stays to catch the rest of that touch */
static bool s_pressed;

static void on_event(lv_event_t *e)
{
    lv_event_code_t code = lv_event_get_code(e);
    if (code == LV_EVENT_PRESSED) {
        s_pressed = true;
        if (s_on && s_on_wake != NULL) {
            s_on_wake();
        }
    } else if (code == LV_EVENT_RELEASED || code == LV_EVENT_PRESS_LOST || code == LV_EVENT_INDEV_RESET) {
        /* INDEV_RESET too: an input reset ends the touch without RELEASED, and a layer left up would eat every touch */
        s_pressed = false;
        if (!s_on) {
            lv_obj_set_hidden(s_root, true);
        }
    }
}

void saver_create(saver_wake_cb_t on_wake)
{
    s_on_wake = on_wake;
    /*
     * On the top layer, above the timer: LVGL looks for the touched object there before the
     * screen, so while this layer shows (clickable, as lv_obj_create makes it) it takes every touch
     */
    s_root = lv_obj_create(lv_layer_top());
    lv_obj_remove_style_all(s_root);
    lv_obj_set_scrollable(s_root, false);
    lv_obj_set_size(s_root, lv_pct(100), lv_pct(100));
    lv_obj_set_style_bg_color(s_root, lv_color_black(), 0);
    lv_obj_set_style_bg_opa(s_root, LV_OPA_COVER, 0);
    lv_obj_add_event_cb(s_root, on_event, LV_EVENT_ALL, NULL);

    s_logo = logo_create(s_root);
    lv_obj_set_hidden(s_root, true);
    s_on = false;
    s_pressed = false;
}

void saver_show(bool on)
{
    if (s_root == NULL) {
        return;
    }
    s_on = on;
    lv_obj_set_hidden(s_logo, !on);
    lv_obj_set_style_bg_opa(s_root, on ? LV_OPA_COVER : LV_OPA_TRANSP, 0);
    if (on) {
        saver_move(0);
        lv_obj_set_hidden(s_root, false);
    } else if (!s_pressed) {
        lv_obj_set_hidden(s_root, true);
    }
}

void saver_move(uint32_t active_for_ms)
{
    if (s_logo == NULL) {
        return;
    }
    lv_obj_t *screen = lv_screen_active();
    int32_t x;
    int32_t y;
    tc_drift_pos(active_for_ms, lv_obj_get_width(screen) - LOGO_SIZE, lv_obj_get_height(screen) - LOGO_SIZE, &x,
                 &y);
    lv_obj_set_pos(s_logo, x, y);
}
