/* The Speaker Buddy logo ring ("face in the colour ring"), drawn with LVGL primitives. */
#pragma once

#include "lvgl.h"

/* Side of the square logo in px */
#define LOGO_SIZE 160

/*
 * Creates the logo as one LOGO_SIZE x LOGO_SIZE object in parent, at its top left: move it with
 * lv_obj_set_pos. Not clickable. Call with the LVGL lock held.
 */
lv_obj_t *logo_create(lv_obj_t *parent);
