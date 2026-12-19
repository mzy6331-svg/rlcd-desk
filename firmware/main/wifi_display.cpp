#include "wifi_display.h"
#include <atomic>
#include <cstring>
#include <cstdio>
#include "freertos/FreeRTOS.h"
#include "freertos/semphr.h"
#include "esp_event.h"
#include "esp_wifi.h"
#include "esp_netif.h"
#include "esp_websocket_client.h"
#include "esp_heap_caps.h"
#include "nvs_flash.h"
#include "nvs.h"
#include "cJSON.h"
#include "lwip/inet.h"

static constexpr size_t FRAME = 15012;
static esp_websocket_client_handle_t client;
static SemaphoreHandle_t mailbox_lock;
static uint8_t *incoming, *latest;
static size_t assembled;
static bool ready;
static std::atomic<bool> online{false};
static std::atomic<const char *> status{"unconfigured"};
static bool storage_ready;

static const char *field(cJSON *root, const char *name) {
    auto value = cJSON_GetObjectItemCaseSensitive(root, name);
    return cJSON_IsString(value) ? value->valuestring : nullptr;
}
static bool valid_config(cJSON *root) {
    const char *ssid = field(root, "ssid"), *password = field(root, "password");
    const char *host = field(root, "host"), *token = field(root, "token");
    auto port = cJSON_GetObjectItemCaseSensitive(root, "port");
    in_addr address{};
    if (!ssid || !password || !host || !token || strlen(ssid) < 1 || strlen(ssid) > 32 ||
        strlen(password) < 8 || strlen(password) > 63 || strlen(token) != 48 ||
        !cJSON_IsNumber(port) || port->valuedouble != port->valueint || port->valueint < 1024 || port->valueint > 65535 ||
        inet_pton(AF_INET, host, &address) != 1) return false;
    const uint32_t ip = ntohl(address.s_addr);
    if (!((ip >> 24) == 10 || (ip >> 20) == 0xac1 || (ip >> 16) == 0xc0a8)) return false;
    for (const char *p = token; *p; ++p) if (!((*p >= '0' && *p <= '9') || (*p >= 'a' && *p <= 'f') || (*p >= 'A' && *p <= 'F'))) return false;
    return true;
}
const char *wifi_display_configure(const uint8_t *bytes, size_t length) {
    if (!storage_ready) return "storage_error";
    auto root = cJSON_ParseWithLength(reinterpret_cast<const char *>(bytes), length);
    if (!root || !valid_config(root)) { cJSON_Delete(root); return "invalid_config"; }
    // Store one value so a power loss cannot mix credentials from two configurations.
    char *text = cJSON_PrintUnformatted(root);
    cJSON_Delete(root);
    if (!text) return "storage_error";
    nvs_handle_t nvs;
    esp_err_t result = nvs_open("rlcd_network", NVS_READWRITE, &nvs);
    if (result == ESP_OK) { result = nvs_set_str(nvs, "config", text); if (result == ESP_OK) result = nvs_commit(nvs); nvs_close(nvs); }
    cJSON_free(text);
    return result == ESP_OK ? "saved" : "storage_error";
}
static void websocket_event(void *, esp_event_base_t, int32_t id, void *event) {
    if (id == WEBSOCKET_EVENT_CONNECTED) { online = true; status = "connected"; }
    if (id == WEBSOCKET_EVENT_DISCONNECTED || id == WEBSOCKET_EVENT_CLOSED) {
        online = false; assembled = 0; status = "pc_unreachable";
        xSemaphoreTake(mailbox_lock, portMAX_DELAY); ready = false; xSemaphoreGive(mailbox_lock);
    }
    if (id != WEBSOCKET_EVENT_DATA) return;
    auto data = static_cast<esp_websocket_event_data_t *>(event);
    if (data->op_code != 2) return; // PC sends each display as one complete binary WS message.
    if (data->payload_offset == 0) assembled = 0;
    if (data->payload_len != FRAME || data->payload_offset != assembled || data->data_len < 0 ||
        assembled + data->data_len > FRAME) { assembled = 0; return; }
    memcpy(incoming + assembled, data->data_ptr, data->data_len); assembled += data->data_len;
    if (assembled != FRAME) return;
    if (memcmp(incoming, "DESK\x01\x01\0\0", 8) == 0) {
        xSemaphoreTake(mailbox_lock, portMAX_DELAY);
        memcpy(latest, incoming, FRAME); ready = true;
        xSemaphoreGive(mailbox_lock);
    }
    assembled = 0;
}
static void network_event(void *, esp_event_base_t base, int32_t id, void *data) {
    if (base == WIFI_EVENT && id == WIFI_EVENT_STA_START) { status = "joining"; esp_wifi_connect(); }
    if (base == WIFI_EVENT && id == WIFI_EVENT_STA_DISCONNECTED) {
        online = false;
        auto reason = static_cast<wifi_event_sta_disconnected_t *>(data)->reason;
        status = reason == WIFI_REASON_NO_AP_FOUND ? "network_not_found" : "wifi_disconnected";
        esp_wifi_connect();
    }
    if (base == IP_EVENT && id == IP_EVENT_STA_GOT_IP) {
        status = "connecting_pc";
        // Start once; the component reconnects the socket after subsequent Wi-Fi outages.
        static bool started = false;
        if (!started) { started = esp_websocket_client_start(client) == ESP_OK; }
    }
}
void wifi_display_init() {
    storage_ready = nvs_flash_init() == ESP_OK; // Never erase existing factory NVS automatically.
    if (!storage_ready) { status = "storage_error"; return; }
    nvs_handle_t nvs;
    if (nvs_open("rlcd_network", NVS_READONLY, &nvs) != ESP_OK) return;
    char text[768]; size_t size = sizeof(text);
    auto result = nvs_get_str(nvs, "config", text, &size); nvs_close(nvs);
    if (result != ESP_OK) return;
    auto config = cJSON_Parse(text);
    if (!config || !valid_config(config)) { cJSON_Delete(config); status = "invalid_config"; return; }
    mailbox_lock = xSemaphoreCreateMutex();
    incoming = static_cast<uint8_t *>(heap_caps_malloc(FRAME, MALLOC_CAP_SPIRAM));
    latest = static_cast<uint8_t *>(heap_caps_malloc(FRAME, MALLOC_CAP_SPIRAM));
    assert(mailbox_lock && incoming && latest);
    ESP_ERROR_CHECK(esp_netif_init());
    ESP_ERROR_CHECK(esp_event_loop_create_default());
    esp_netif_create_default_wifi_sta();
    wifi_init_config_t init = WIFI_INIT_CONFIG_DEFAULT();
    ESP_ERROR_CHECK(esp_wifi_init(&init));
    ESP_ERROR_CHECK(esp_wifi_set_storage(WIFI_STORAGE_RAM));
    wifi_config_t station{};
    memcpy(station.sta.ssid, field(config, "ssid"), strlen(field(config, "ssid")));
    memcpy(station.sta.password, field(config, "password"), strlen(field(config, "password")));
    station.sta.threshold.authmode = WIFI_AUTH_WPA2_PSK;
    char uri[192];
    snprintf(uri, sizeof(uri), "ws://%s:%d/ws/device?token=%s", field(config, "host"),
        cJSON_GetObjectItemCaseSensitive(config, "port")->valueint, field(config, "token"));
    esp_websocket_client_config_t ws{};
    ws.uri = uri; ws.buffer_size = 4096; ws.reconnect_timeout_ms = 3000; ws.network_timeout_ms = 3000;
    ws.task_stack = 6144;
    client = esp_websocket_client_init(&ws); assert(client);
    cJSON_Delete(config); memset(text, 0, sizeof(text)); memset(uri, 0, sizeof(uri));
    ESP_ERROR_CHECK(esp_websocket_register_events(client, WEBSOCKET_EVENT_ANY, websocket_event, nullptr));
    ESP_ERROR_CHECK(esp_event_handler_register(WIFI_EVENT, ESP_EVENT_ANY_ID, network_event, nullptr));
    ESP_ERROR_CHECK(esp_event_handler_register(IP_EVENT, IP_EVENT_STA_GOT_IP, network_event, nullptr));
    ESP_ERROR_CHECK(esp_wifi_set_mode(WIFI_MODE_STA));
    ESP_ERROR_CHECK(esp_wifi_set_config(WIFI_IF_STA, &station));
    ESP_ERROR_CHECK(esp_wifi_start());
    esp_wifi_set_ps(WIFI_PS_NONE);
}
bool wifi_display_take(uint8_t *frame) {
    if (!mailbox_lock || !online) return false;
    xSemaphoreTake(mailbox_lock, portMAX_DELAY);
    bool available = ready;
    if (available) { memcpy(frame, latest, FRAME); ready = false; }
    xSemaphoreGive(mailbox_lock);
    return available;
}
void wifi_display_heartbeat(const char *json) {
    if (online) esp_websocket_client_send_text(client, json, strlen(json), pdMS_TO_TICKS(100));
}
bool wifi_display_connected() { return online; }
const char *wifi_display_status() { return status; }
