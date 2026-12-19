#include <cmath>
#include <cstdint>
#include <algorithm>
#include "freertos/FreeRTOS.h"
#include "freertos/task.h"
#include "driver/gpio.h"
#include "driver/i2c_master.h"
#include "esp_heap_caps.h"
#include "esp_log.h"
#include "esp_timer.h"
#include "display_bsp.h"
#include "codec_board.h"
#include "codec_init.h"

static const char *TAG = "DESK_SELFTEST";
extern const uint8_t artwork[] asm("_binary_selftest_bin_start");
static esp_codec_dev_handle_t speaker = nullptr, microphone = nullptr;
static i2c_master_dev_handle_t sensor = nullptr;
static i2c_master_dev_handle_t dac_diagnostic = nullptr;

static void audio_status() {
    int volume = -1; bool muted = true;
    if (speaker) {
        esp_codec_dev_get_out_vol(speaker, &volume);
        esp_codec_dev_get_out_mute(speaker, &muted);
    }
    ESP_LOGI(TAG, "AUDIO volume=%d mute=%d PA46=%d", volume, muted, gpio_get_level(GPIO_NUM_46));
    if (dac_diagnostic) {
        const uint8_t registers[] = {0x00, 0x01, 0x09, 0x0d, 0x12, 0x31, 0x32, 0x37};
        for (uint8_t reg : registers) {
            uint8_t value = 0;
            if (i2c_master_transmit_receive(dac_diagnostic, &reg, 1, &value, 1, 100) == ESP_OK)
                ESP_LOGI(TAG, "ES8311 reg[%02x]=%02x", reg, value);
        }
    }
}

static void draw(DisplayPort &display, bool checker) {
    for (int y = 0; y < 300; ++y) for (int x = 0; x < 400; ++x) {
        bool black = checker ? ((x / 25 + y / 25) % 2 == 0)
                             : ((artwork[y * 50 + x / 8] & (0x80 >> (x % 8))) != 0);
        display.RLCD_SetPixel(x, y, black ? ColorBlack : ColorWhite);
    }
    display.RLCD_Display();
}

static uint8_t crc(const uint8_t *bytes) {
    uint8_t c = 0xff;
    for (int i = 0; i < 2; ++i) {
        c ^= bytes[i];
        for (int b = 0; b < 8; ++b) c = (c & 0x80) ? (c << 1) ^ 0x31 : c << 1;
    }
    return c;
}

static void read_sensor() {
    if (!sensor) return;
    uint8_t wake[] = {0x35, 0x17}, measure[] = {0x78, 0x66}, sleep[] = {0xb0, 0x98}, data[6];
    esp_err_t result = i2c_master_transmit(sensor, wake, sizeof(wake), 100);
    vTaskDelay(pdMS_TO_TICKS(2));
    if (result == ESP_OK) result = i2c_master_transmit(sensor, measure, sizeof(measure), 100);
    vTaskDelay(pdMS_TO_TICKS(20));
    if (result == ESP_OK) result = i2c_master_receive(sensor, data, sizeof(data), 100);
    i2c_master_transmit(sensor, sleep, sizeof(sleep), 100);
    if (result == ESP_OK && crc(data) == data[2] && crc(data + 3) == data[5]) {
        // Report raw calibrated sensor output; don't guess a fixed board heat offset.
        float t = -45.0f + 175.0f * ((data[0] << 8) | data[1]) / 65536.0f;
        float h = 100.0f * ((data[3] << 8) | data[4]) / 65536.0f;
        ESP_LOGI(TAG, "SENSOR PASS temperature=%.2f C humidity=%.2f %%", t, h);
    } else ESP_LOGW(TAG, "SENSOR FAIL: I2C=%s or CRC mismatch", esp_err_to_name(result));
}

static void beep() {
    if (!speaker) { ESP_LOGW(TAG, "Speaker unavailable"); return; }
    audio_status();
    int64_t started = esp_timer_get_time();
    int16_t samples[480 * 2];
    // Two 0.5-second notes with a 0.1-second gap, then silence to drain DMA.
    // Moderate PCM amplitude and volume; no automatic sound on boot.
    for (int block = 0; block < 60; ++block) {
        for (int i = 0; i < 480; ++i) {
            bool sounding = block < 25 || (block >= 30 && block < 55);
            int n = (block < 30 ? block : block - 30) * 480 + i;
            float envelope = sounding ? std::min(1.0f, std::min(n / 480.0f, (11999 - n) / 480.0f)) : 0.0f;
            int frequency = block < 30 ? 660 : 880;
            int16_t value = static_cast<int16_t>(8000 * envelope * std::sin(6.2831853f * frequency * n / 24000));
            samples[2 * i] = samples[2 * i + 1] = value;
        }
        if (esp_codec_dev_write(speaker, samples, sizeof(samples)) != ESP_CODEC_DEV_OK) {
            ESP_LOGE(TAG, "Speaker write failed"); return;
        }
    }
    ESP_LOGI(TAG, "SPEAKER two-tone written, elapsed=%lld ms; confirm sound by ear", (esp_timer_get_time() - started) / 1000);
}

static void microphone_task(void *) {
    int16_t samples[480 * 2];
    int64_t last = 0;
    while (true) {
        if (esp_codec_dev_read(microphone, samples, sizeof(samples)) != ESP_CODEC_DEV_OK) {
            ESP_LOGE(TAG, "MIC read failed"); vTaskDelay(pdMS_TO_TICKS(1000)); continue;
        }
        if (esp_timer_get_time() - last < 1000000) continue;
        last = esp_timer_get_time();
        double left = 0, right = 0; int peak = 0;
        for (int i = 0; i < 480; ++i) {
            left += static_cast<double>(samples[2 * i]) * samples[2 * i];
            right += static_cast<double>(samples[2 * i + 1]) * samples[2 * i + 1];
            peak = std::max(peak, std::max(std::abs(static_cast<int>(samples[2 * i])), std::abs(static_cast<int>(samples[2 * i + 1]))));
        }
        ESP_LOGI(TAG, "MIC rms_left=%.0f rms_right=%.0f peak=%d (speak to check changes)", std::sqrt(left / 480), std::sqrt(right / 480), peak);
    }
}

extern "C" void app_main() {
    ESP_LOGI(TAG, "RLCD Desk hardware selftest 0.1.1 audio diagnostic; no Wi-Fi or cloud connection");
    ESP_LOGI(TAG, "PSRAM free=%u bytes", static_cast<unsigned>(heap_caps_get_free_size(MALLOC_CAP_SPIRAM)));
    DisplayPort display(12, 11, 5, 40, 41, 400, 300);
    display.RLCD_Init(); draw(display, false);
    ESP_LOGI(TAG, "DISPLAY sent; confirm orientation, border and black/white pixels visually");
    gpio_config_t buttons = {};
    buttons.pin_bit_mask = (1ULL << 0) | (1ULL << 18);
    buttons.mode = GPIO_MODE_INPUT; buttons.pull_up_en = GPIO_PULLUP_ENABLE;
    ESP_ERROR_CHECK(gpio_config(&buttons));

    set_codec_board_type("S3_RLCD_4_2");
    codec_init_cfg_t audio = {};
    audio.in_mode = CODEC_I2S_MODE_TDM; audio.out_mode = CODEC_I2S_MODE_TDM;
    audio.in_use_tdm = false; audio.reuse_dev = false;
    if (init_codec(&audio) == 0) {
        speaker = get_playback_handle(); microphone = get_record_handle();
        esp_codec_dev_sample_info_t format = {};
        format.sample_rate = 24000; format.channel = 2; format.bits_per_sample = 16;
        if (!speaker || esp_codec_dev_open(speaker, &format) != ESP_CODEC_DEV_OK) speaker = nullptr;
        if (!microphone || esp_codec_dev_open(microphone, &format) != ESP_CODEC_DEV_OK) microphone = nullptr;
        if (speaker) {
            int vol_result = esp_codec_dev_set_out_vol(speaker, 70);
            int mute_result = esp_codec_dev_set_out_mute(speaker, false);
            ESP_LOGI(TAG, "Speaker volume/mute result=%d/%d", vol_result, mute_result);
        }
        if (microphone) {
            esp_codec_dev_set_in_gain(microphone, 24);
            xTaskCreate(microphone_task, "mic_check", 4096, nullptr, 4, nullptr);
        }
        ESP_LOGI(TAG, "CODEC speaker=%s microphone=%s", speaker ? "OPEN" : "FAIL", microphone ? "OPEN" : "FAIL");
    } else ESP_LOGE(TAG, "CODEC initialization failed; display/buttons remain testable");

    auto bus = static_cast<i2c_master_bus_handle_t>(get_i2c_bus_handle(0));
    if (bus) {
        i2c_device_config_t cfg = {};
        cfg.dev_addr_length = I2C_ADDR_BIT_LEN_7; cfg.device_address = 0x70; cfg.scl_speed_hz = 100000;
        if (i2c_master_bus_add_device(bus, &cfg, &sensor) != ESP_OK) sensor = nullptr;
        cfg.device_address = 0x18;
        if (i2c_master_bus_add_device(bus, &cfg, &dac_diagnostic) != ESP_OK) dac_diagnostic = nullptr;
    }
    // GPIO reads require input enable; preserve the codec driver's output state.
    gpio_input_enable(GPIO_NUM_46);
    audio_status();
    bool checker = false;
    int old0 = 1, old18 = 1, stable0 = 1, stable18 = 1, count0 = 0, count18 = 0;
    int64_t nextSensor = 0;
    while (true) {
        int b0 = gpio_get_level(GPIO_NUM_0), b18 = gpio_get_level(GPIO_NUM_18);
        count0 = b0 == old0 ? count0 + 1 : 0; old0 = b0;
        count18 = b18 == old18 ? count18 + 1 : 0; old18 = b18;
        if (count0 == 3 && stable0 != b0) {
            stable0 = b0; ESP_LOGI(TAG, "BUTTON BOOT=%d", b0);
            if (!b0) { checker = !checker; draw(display, checker); }
        }
        if (count18 == 3 && stable18 != b18) {
            stable18 = b18; ESP_LOGI(TAG, "BUTTON GPIO18=%d", b18);
            if (!b18) beep();
        }
        if (esp_timer_get_time() >= nextSensor) { read_sensor(); nextSensor = esp_timer_get_time() + 3000000; }
        vTaskDelay(pdMS_TO_TICKS(10));
    }
}
