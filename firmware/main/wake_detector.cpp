#include "wake_detector.h"
#include <algorithm>
#include <atomic>
#include <cstring>
#include "freertos/FreeRTOS.h"
#include "freertos/task.h"
#include "freertos/queue.h"
#include "esp_heap_caps.h"
#include "esp_timer.h"
#include "esp_mn_models.h"
#include "esp_mn_speech_commands.h"
#include "model_path.h"

namespace {
struct Frame { uint32_t epoch; int16_t samples[320]; };
QueueHandle_t frames;
esp_mn_iface_t *model;
model_iface_data_t *data;
int16_t *chunk;
int chunk_size;
WakeCallback on_wake;
std::atomic<uint32_t> maximum_us{0};

void detect_task(void *) {
    Frame frame; int used = 0; uint32_t epoch = 0;
    while (true) {
        // Clear partial words when listening stops or the input drops a frame.
        if (!xQueueReceive(frames, &frame, pdMS_TO_TICKS(100))) {
            if (used || epoch) { model->clean(data); used = 0; epoch = 0; }
            continue;
        }
        if (epoch != frame.epoch) { model->clean(data); used = 0; epoch = frame.epoch; }
        for (int at = 0; at < 320;) {
            int count = std::min(320 - at, chunk_size - used);
            memcpy(chunk + used, frame.samples + at, count * sizeof(int16_t));
            used += count; at += count;
            if (used != chunk_size) continue;
            int64_t before = esp_timer_get_time();
            auto state = model->detect(data, chunk); used = 0;
            maximum_us.store(std::max(maximum_us.load(), uint32_t(esp_timer_get_time() - before)));
            if (state == ESP_MN_STATE_DETECTED) {
                auto result = model->get_results(data);
                if (result && result->num > 0 && result->command_id[0] == 1) on_wake(epoch);
                model->clean(data);
            } else if (state == ESP_MN_STATE_TIMEOUT) model->clean(data);
        }
    }
}
}

bool wake_detector_init(WakeCallback callback) {
    auto models = esp_srmodel_init("model");
    auto name = models ? esp_srmodel_filter(models, ESP_MN_PREFIX, ESP_MN_CHINESE) : nullptr;
    model = name ? esp_mn_handle_from_name(name) : nullptr;
    data = model ? model->create(name, 3000) : nullptr;
    if (!data || model->get_samp_rate(data) != 16000) return false;
    model->set_det_threshold(data, 0.2f);
    if (esp_mn_commands_alloc(model, data) != ESP_OK ||
        esp_mn_commands_add(1, "xiao dou bao") != ESP_OK || esp_mn_commands_update()) return false;
    chunk_size = model->get_samp_chunksize(data);
    if (chunk_size <= 0 || chunk_size > 4096) return false;
    chunk = static_cast<int16_t *>(heap_caps_malloc(chunk_size * sizeof(int16_t), MALLOC_CAP_INTERNAL | MALLOC_CAP_8BIT));
    frames = xQueueCreate(8, sizeof(Frame));
    if (!chunk || !frames) return false;
    on_wake = callback;
    return xTaskCreatePinnedToCore(detect_task, "local_wake", 8192, nullptr, 2, nullptr, 1) == pdPASS;
}

bool wake_detector_feed(const int16_t *samples, uint32_t epoch) {
    if (!frames) return false;
    Frame frame; frame.epoch = epoch; memcpy(frame.samples, samples, sizeof(frame.samples));
    return xQueueSend(frames, &frame, 0) == pdTRUE;
}
uint32_t wake_detector_max_us() { return maximum_us.load(); }
