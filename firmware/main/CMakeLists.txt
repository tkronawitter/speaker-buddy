idf_component_register(
    SRCS "main.c" "ui.c" "startup.c" "logo.c" "saver.c" "input.c" "link.c" "clock_store.c" "fonts/digits_147.c" "fonts/digits_120.c" "fonts/digits_76.c"
    INCLUDE_DIRS "."
)

# The generated fonts include "lvgl.h" only with this set, else "lvgl/lvgl.h"
set_source_files_properties("fonts/digits_147.c" "fonts/digits_120.c" "fonts/digits_76.c" PROPERTIES COMPILE_DEFINITIONS LV_LVGL_H_INCLUDE_SIMPLE)
