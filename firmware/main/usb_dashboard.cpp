#include <algorithm>
#include <cstdint>
#include <cstring>
#include <cstdio>
#include "freertos/FreeRTOS.h"
#include "freertos/task.h"
#include "driver/i2c_master.h"
#include "driver/usb_serial_jtag.h"
#include "esp_log.h"
#include "esp_timer.h"
#include "esp_rom_crc.h"
#include "esp_heap_caps.h"
#include "display_bsp.h"
#include "wifi_display.h"
#include "esp_system.h"
#include "cJSON.h"
#include "voice_audio.h"
#include "codec_init.h"

static constexpr size_t FRAME_BYTES = 15000;
static constexpr size_t PACKET_BYTES = FRAME_BYTES + 24;
extern const uint8_t artwork[] asm("_binary_usb_waiting_bin_start");
static i2c_master_dev_handle_t sensor = nullptr;

static uint32_t u32(const uint8_t *p) {
    return uint32_t(p[0]) | uint32_t(p[1]) << 8 | uint32_t(p[2]) << 16 | uint32_t(p[3]) << 24;
}
static void put32(uint8_t *p, uint32_t value) {
    for (int i = 0; i < 4; ++i) p[i] = value >> (8 * i);
}
static bool send_payload(const uint8_t *payload, size_t length) {
    uint8_t bytes[12];
    memcpy(bytes, "RLC1", 4); put32(bytes + 4, length);
    put32(bytes + 8, esp_rom_crc32_le(0, payload, length));
    return usb_serial_jtag_write_bytes(bytes, 12, pdMS_TO_TICKS(50)) == 12 &&
        usb_serial_jtag_write_bytes(payload, length, pdMS_TO_TICKS(50)) == length;
}
static void send_json(const char *json) { send_payload(reinterpret_cast<const uint8_t *>(json), strlen(json)); }
static void draw(DisplayPort &display, const uint8_t *mono) {
    for (int y = 0; y < 300; ++y) for (int x = 0; x < 400; ++x)
        display.RLCD_SetPixel(x, y, (mono[y * 50 + x / 8] & (0x80 >> (x % 8))) ? ColorBlack : ColorWhite);
    display.RLCD_Display();
}
static uint8_t crc8(const uint8_t *data) {
    uint8_t crc = 0xff;
    for (int i = 0; i < 2; ++i) {
        crc ^= data[i];
        for (int b = 0; b < 8; ++b) crc = (crc & 0x80) ? (crc << 1) ^ 0x31 : crc << 1;
    }
    return crc;
}
static void heartbeat(uint32_t frames, uint32_t invalid, uint32_t draw_ms, const char *transport) {
    uint8_t wake[] = {0x35, 0x17}, measure[] = {0x78, 0x66}, sleep[] = {0xb0, 0x98}, data[6];
    bool valid = false; float temperature = 0, humidity = 0;
    if (sensor) {
        esp_err_t result = i2c_master_transmit(sensor, wake, 2, 100);
        vTaskDelay(pdMS_TO_TICKS(2));
        if (result == ESP_OK) result = i2c_master_transmit(sensor, measure, 2, 100);
        vTaskDelay(pdMS_TO_TICKS(20));
        if (result == ESP_OK) result = i2c_master_receive(sensor, data, 6, 100);
        i2c_master_transmit(sensor, sleep, 2, 100);
        valid = result == ESP_OK && crc8(data) == data[2] && crc8(data + 3) == data[5];
        if (valid) {
            temperature = -45 + 175.0f * ((data[0] << 8) | data[1]) / 65536;
            humidity = 100.0f * ((data[3] << 8) | data[4]) / 65536;
        }
    }
    char json[800]; char voice[400]; voice_audio_status(voice, sizeof(voice));
    char readings[80] = "";
    if (valid) snprintf(readings, sizeof(readings), ",\"temperature\":%.2f,\"humidity\":%.2f", temperature, humidity);
    snprintf(json, sizeof(json), "{\"type\":\"heartbeat\",\"firmware\":\"0.7.0-usb-dialog\",\"frames\":%lu,\"invalid\":%lu,\"drawMs\":%lu,\"transport\":\"%s\",\"wifi\":\"%s\"%s%s}",
        (unsigned long)frames, (unsigned long)invalid, (unsigned long)draw_ms, transport, wifi_display_status(), readings, voice);
    send_json(json);
    wifi_display_heartbeat(json);
}

extern "C" void app_main() {
    // Boot text may precede framing; no text logs may interleave binary USB output.
    esp_log_level_set("*", ESP_LOG_NONE);
    DisplayPort display(12, 11, 5, 40, 41, 400, 300);
    display.RLCD_Init(); draw(display, artwork);
    usb_serial_jtag_driver_config_t usb = {.tx_buffer_size = 16384, .rx_buffer_size = 32768};
    ESP_ERROR_CHECK(usb_serial_jtag_driver_install(&usb));
    voice_audio_init(send_payload);
    auto bus = static_cast<i2c_master_bus_handle_t>(get_i2c_bus_handle(0));
    i2c_device_config_t sensor_cfg = {};
    sensor_cfg.dev_addr_length = I2C_ADDR_BIT_LEN_7; sensor_cfg.device_address = 0x70; sensor_cfg.scl_speed_hz = 100000;
    if (bus) i2c_master_bus_add_device(bus, &sensor_cfg, &sensor);
    wifi_display_init();
    auto buffer = static_cast<uint8_t *>(heap_caps_malloc(PACKET_BYTES, MALLOC_CAP_SPIRAM));
    assert(buffer);
    size_t used = 0; uint32_t frames = 0, invalid = 0, draw_ms = 0;
    int64_t last_frame = 0, last_usb_frame = 0, last_byte = 0, next_heartbeat = 0;
    auto wifi_frame = static_cast<uint8_t *>(heap_caps_malloc(FRAME_BYTES + 12, MALLOC_CAP_SPIRAM));
    assert(wifi_frame);
    const char *transport = "none";
    bool showing_live = false;
    while (true) {
        int received = usb_serial_jtag_read_bytes(buffer + used, PACKET_BYTES - used, pdMS_TO_TICKS(20));
        if (received > 0) { used += received; last_byte = esp_timer_get_time(); }
        while (used >= 4) {
            if (memcmp(buffer, "RLC1", 4) != 0) { memmove(buffer, buffer + 1, --used); continue; }
            if (used < 12) break;
            uint32_t size = u32(buffer + 4);
            if (size != FRAME_BYTES + 12 && (size == 0 || size > 4108)) { ++invalid; memmove(buffer, buffer + 1, --used); continue; }
            if (used < size + 12) break;
            const uint8_t *payload = buffer + 12;
            if (u32(buffer + 8) != esp_rom_crc32_le(0, payload, size)) {
                ++invalid; memmove(buffer, buffer + 1, --used); continue;
            }
            if (size >= 12 && memcmp(payload, "DESK\x01\x02\0\0", 8) == 0) {
                if (!voice_audio_receive(payload, size)) break;
                char ack[100]; snprintf(ack, sizeof(ack), "{\"type\":\"audio.ack\",\"streamId\":%lu}", (unsigned long)u32(payload + 8)); send_json(ack);
                used -= size + 12; memmove(buffer, buffer + size + 12, used); continue;
            }
            if (size <= 1024) {
                auto command = cJSON_ParseWithLength(reinterpret_cast<const char *>(payload), size);
                auto type = command ? cJSON_GetObjectItemCaseSensitive(command, "type") : nullptr;
                if (cJSON_IsString(type) && strcmp(type->valuestring, "wifi.configure") == 0) {
                    const char *result = wifi_display_configure(payload, size);
                    char response[96]; snprintf(response, sizeof(response), "{\"type\":\"wifi.configured\",\"status\":\"%s\"}", result);
                    send_json(response);
                    if (strcmp(result, "saved") == 0) { vTaskDelay(pdMS_TO_TICKS(300)); esp_restart(); }
                }
                else voice_audio_receive(payload, size);
                cJSON_Delete(command);
                used -= size + 12; memmove(buffer, buffer + size + 12, used); continue;
            }
            if (size != FRAME_BYTES + 12 || memcmp(payload, "DESK\x01\x01\0\0", 8) != 0) {
                ++invalid; used -= size + 12; memmove(buffer, buffer + size + 12, used); continue;
            }
            int64_t started = esp_timer_get_time();
            draw(display, payload + 12);
            draw_ms = (esp_timer_get_time() - started) / 1000;
            last_frame = esp_timer_get_time(); last_usb_frame = last_frame; transport = "usb"; showing_live = true; ++frames;
            char ack[80]; snprintf(ack, sizeof(ack), "{\"type\":\"frame.ack\",\"seq\":%lu}", (unsigned long)u32(payload + 8));
            send_json(ack);
            used -= size + 12;
            memmove(buffer, buffer + size + 12, used);
        }
        int64_t now = esp_timer_get_time();
        voice_audio_tick(last_usb_frame && now - last_usb_frame < 5000000);
        if (wifi_display_take(wifi_frame) && (!last_usb_frame || now - last_usb_frame > 3000000)) {
            int64_t started = esp_timer_get_time(); draw(display, wifi_frame + 12);
            draw_ms = (esp_timer_get_time() - started) / 1000;
            last_frame = esp_timer_get_time(); transport = "wifi"; showing_live = true; ++frames;
        }
        if (used && now - last_byte > 1000000) { used = 0; ++invalid; }
        if (showing_live && now - last_frame > 5000000) { draw(display, artwork); showing_live = false; transport = "none"; }
        if (now >= next_heartbeat) { heartbeat(frames, invalid, draw_ms, transport); next_heartbeat = now + 2000000; }
        vTaskDelay(pdMS_TO_TICKS(1));
    }
}

