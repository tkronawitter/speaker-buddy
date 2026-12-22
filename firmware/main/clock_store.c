#include "clock_store.h"

#include "esp_log.h"
#include "nvs.h"
#include "nvs_flash.h"
#include "timer_core/persist.h"

static const char *TAG = "clock_store";

#define STORE_NAMESPACE "sb"
#define STORE_KEY "clock"
#define BRIGHTNESS_KEY "bright"

static nvs_handle_t s_handle;
static bool s_open;

static tc_nvs_init_result_t init_result(esp_err_t err)
{
    switch (err) {
    case ESP_OK:
        return TC_NVS_INIT_OK;
    case ESP_ERR_NVS_NO_FREE_PAGES:
        return TC_NVS_INIT_NO_FREE_PAGES;
    case ESP_ERR_NVS_NEW_VERSION_FOUND:
        return TC_NVS_INIT_NEW_VERSION;
    default:
        return TC_NVS_INIT_OTHER_ERROR;
    }
}

bool clock_store_open(void)
{
    esp_err_t err = nvs_flash_init();
    tc_nvs_init_action_t action = tc_nvs_init_action(init_result(err), false);
    if (action == TC_NVS_ERASE_AND_RETRY) {
        ESP_LOGW(TAG, "NVS init failed (%s), erasing the partition and trying once more", esp_err_to_name(err));
        esp_err_t erased = nvs_flash_erase();
        err = erased == ESP_OK ? nvs_flash_init() : erased;
        action = tc_nvs_init_action(init_result(err), true);
    }
    if (action != TC_NVS_USE) {
        ESP_LOGE(TAG, "NVS init failed (%s): running without a clock record in flash", esp_err_to_name(err));
        return false;
    }

    err = nvs_open(STORE_NAMESPACE, NVS_READWRITE, &s_handle);
    if (err != ESP_OK) {
        ESP_LOGE(TAG, "NVS open failed (%s): running without a clock record in flash", esp_err_to_name(err));
        return false;
    }
    s_open = true;
    return true;
}

bool clock_store_read(tc_snapshot_t *out, bool *present)
{
    *present = false;
    if (!s_open) {
        return false;
    }
    size_t size = sizeof *out;
    esp_err_t err = nvs_get_blob(s_handle, STORE_KEY, out, &size);
    if (err == ESP_ERR_NVS_NOT_FOUND) {
        return true;
    }
    if (err != ESP_OK || size != sizeof *out) {
        /* A blob of another size (older layout) is there: present, but it will not decode */
        *present = err == ESP_OK || err == ESP_ERR_NVS_INVALID_LENGTH;
        tc_snapshot_clear(out);
        return err == ESP_OK || err == ESP_ERR_NVS_INVALID_LENGTH;
    }
    *present = true;
    return true;
}

bool clock_store_write(const tc_snapshot_t *record)
{
    if (!s_open) {
        return false;
    }
    esp_err_t err = nvs_set_blob(s_handle, STORE_KEY, record, sizeof *record);
    if (err == ESP_OK) {
        err = nvs_commit(s_handle);
    }
    return err == ESP_OK;
}

bool clock_store_erase(void)
{
    if (!s_open) {
        return false;
    }
    esp_err_t err = nvs_erase_key(s_handle, STORE_KEY);
    if (err == ESP_ERR_NVS_NOT_FOUND) {
        return true;
    }
    if (err == ESP_OK) {
        err = nvs_commit(s_handle);
    }
    return err == ESP_OK;
}

bool clock_store_read_brightness(uint8_t *percent)
{
    return s_open && nvs_get_u8(s_handle, BRIGHTNESS_KEY, percent) == ESP_OK;
}

bool clock_store_write_brightness(uint8_t percent)
{
    if (!s_open) {
        return false;
    }
    esp_err_t err = nvs_set_u8(s_handle, BRIGHTNESS_KEY, percent);
    if (err == ESP_OK) {
        err = nvs_commit(s_handle);
    }
    return err == ESP_OK;
}
