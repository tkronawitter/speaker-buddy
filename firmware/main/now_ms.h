/* The time base of the firmware: every timer_core call in main/ takes its now_ms from here. */
#pragma once

#include <stdint.h>

#include "esp_timer.h"

/* Milliseconds since boot; timer_core takes the wrap after 49.7 days through unsigned arithmetic */
static inline uint32_t now_ms(void)
{
    return (uint32_t)(esp_timer_get_time() / 1000);
}
