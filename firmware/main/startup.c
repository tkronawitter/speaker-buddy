#include "startup.h"

#include <stdint.h>

#include "logo.h"
#include "lvgl.h"

#define LOGO_TOP 30
#define TITLE_Y 205
#define VERSION_Y 268

#define COLOR_VERSION 0x9e9e9e

static lv_obj_t *s_root;

static void create_text(const char *text, const lv_font_t *font, uint32_t color, int32_t y)
{
    lv_obj_t *label = lv_label_create(s_root);
    lv_obj_set_clickable(label, false);
    lv_obj_set_style_text_font(label, font, 0);
    lv_obj_set_style_text_color(label, lv_color_hex(color), 0);
    lv_label_set_text(label, text);
    lv_obj_align(label, LV_ALIGN_TOP_MID, 0, y);
}

void startup_create(const char *version)
{
    s_root = lv_obj_create(lv_layer_top());
    lv_obj_remove_style_all(s_root);
    lv_obj_set_clickable(s_root, false);
    lv_obj_set_scrollable(s_root, false);
    lv_obj_set_size(s_root, lv_pct(100), lv_pct(100));
    lv_obj_set_style_bg_color(s_root, lv_color_black(), 0);
    lv_obj_set_style_bg_opa(s_root, LV_OPA_COVER, 0);

    lv_obj_t *logo = logo_create(s_root);
    lv_obj_set_pos(logo, (lv_obj_get_width(lv_screen_active()) - LOGO_SIZE) / 2, LOGO_TOP);

    create_text("Speaker Buddy", &lv_font_montserrat_48, 0xffffff, TITLE_Y);
    create_text(version != NULL ? version : "", &lv_font_montserrat_28, COLOR_VERSION, VERSION_Y);
}

void startup_set_visible(bool visible)
{
    if (s_root != NULL) {
        lv_obj_set_hidden(s_root, !visible);
    }
}
