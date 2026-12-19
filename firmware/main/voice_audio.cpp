#include "voice_audio.h"
#include <algorithm>
#include <cmath>
#include <cstdio>
#include <cstring>
#include "freertos/FreeRTOS.h"
#include "freertos/task.h"
#include "freertos/semphr.h"
#include "freertos/queue.h"
#include "driver/gpio.h"
#include "esp_heap_caps.h"
#include "esp_random.h"
#include "esp_timer.h"
#include "codec_board.h"
#include "codec_init.h"
#include "cJSON.h"
#include "nvs_flash.h"
#include "nvs.h"
#include "wake_detector.h"
#include "esp_vad.h"

static constexpr size_t INPUT_CAPACITY = 24000 * 2 * 30;
static constexpr size_t OUTPUT_CAPACITY = 24000 * 2 * 4;
static constexpr unsigned CUE_SAMPLES = 6720; // 120 ms + 40 ms gap + 120 ms.
static esp_codec_dev_handle_t speaker, microphone;
static SemaphoreHandle_t gate;
static VoiceSender send_packet;
struct Event { const char *type; uint32_t id; bool automatic, continuation; };
static QueueHandle_t events;
static uint8_t *input, *output;
static size_t captured, uploaded, read_pos, write_pos, buffered;
static uint32_t request_id, output_id;
static uint32_t canceled_ids[8]; static unsigned canceled_index;
static bool held, ready, released, output_active, output_end, connected;
static int64_t started;
static uint32_t mic_rms, played_bytes;
static const char *phase = "idle";
static uint8_t volume = 70;
static nvs_handle_t preferences;
static bool preferences_ready;
static bool wake_capable, wake_enabled, automatic;
static bool output_continue;
static int64_t followup_after;
static uint32_t followup_count;
static uint32_t wake_epoch = 1, wake_count, wake_dropped, wake_cues;
static int64_t wake_after, capture_after;
static unsigned beep_remaining;
static vad_handle_t vad;
static WakeEndpoint endpoint;

static uint32_t u32(const uint8_t *p) { return uint32_t(p[0]) | uint32_t(p[1]) << 8 | uint32_t(p[2]) << 16 | uint32_t(p[3]) << 24; }
static void emit(const char *type, uint32_t id, bool auto_record = false, bool continuation = false) { Event event{type, id, auto_record, continuation}; xQueueSend(events, &event, 0); }
static void clear_output() { buffered = read_pos = write_pos = 0; output_active = output_end = output_continue = false; }
static void remember_cancel(uint32_t id) { if (id) canceled_ids[canceled_index++ % 8] = id; }
static bool was_canceled(uint32_t id) { for (uint32_t value : canceled_ids) if (value && value == id) return true; return false; }
static void cancel() {
    if (request_id) emit("voice.cancel", request_id);
    else if (output_active || followup_after) emit("voice.cancel", output_id);
    remember_cancel(request_id); if (output_active) remember_cancel(output_id);
    held = ready = released = false; captured = uploaded = 0; request_id = 0;
    clear_output(); phase = "idle"; automatic = false; beep_remaining = 0; followup_after = 0;
    ++wake_epoch; wake_after = esp_timer_get_time() + 1000000;
}
static bool can_wake() {
    return wake_capable && wake_enabled && connected && !request_id && !held && !output_active && !followup_after &&
        esp_timer_get_time() >= wake_after;
}
static void begin_recording(bool from_wake, bool continuation = false) {
    ++wake_epoch;
    request_id = esp_random(); if (!request_id) request_id = 1;
    captured = uploaded = 0; ready = released = false;
    started = esp_timer_get_time(); held = true; automatic = from_wake;
    // The playback task releases recording only after the complete local cue.
    capture_after = from_wake ? INT64_MAX : started;
    phase = "recording"; played_bytes = 0; followup_after = 0;
    if (from_wake) {
        if (continuation) ++followup_count; else ++wake_count;
        beep_remaining = CUE_SAMPLES; endpoint.reset(continuation ? 8000 : 5000); vad_reset_trigger(vad);
    }
    emit("voice.begin", request_id, from_wake, continuation);
}
static void on_wake(uint32_t epoch) {
    xSemaphoreTake(gate, portMAX_DELAY);
    if (epoch == wake_epoch && can_wake()) begin_recording(true);
    xSemaphoreGive(gate);
}
static void record_task(void *) {
    int16_t stereo[480 * 2];
    int16_t mono[320]; WakeResampler resampler;
    int key_prev = 1, key_stable = 1, key_count = 0, boot_prev = 1, boot_stable = 1, boot_count = 0;
    while (true) {
        if (esp_codec_dev_read(microphone, stereo, sizeof(stereo)) != ESP_CODEC_DEV_OK) {
            xSemaphoreTake(gate, portMAX_DELAY); cancel(); phase = "codec_error"; xSemaphoreGive(gate);
            vTaskDelay(pdMS_TO_TICKS(100)); continue;
        }
        resampler.process(stereo, mono);
        int key = gpio_get_level(GPIO_NUM_18), boot = gpio_get_level(GPIO_NUM_0);
        key_count = key == key_prev ? std::min(key_count + 1, 3) : 0; key_prev = key;
        boot_count = boot == boot_prev ? std::min(boot_count + 1, 3) : 0; boot_prev = boot;
        xSemaphoreTake(gate, portMAX_DELAY);
        if (boot_count == 2 && boot_stable != boot) { boot_stable = boot; if (!boot) cancel(); }
        if (key_count == 2 && key_stable != key) {
            key_stable = key;
            if (!key) {
                cancel();
                if (connected) begin_recording(false); else phase = "usb_required";
            } else if (held) { held = false; released = true; phase = "waiting"; }
        }
        double energy = 0;
        for (int i = 0; i < 480; ++i) energy += double(stereo[i * 2]) * stereo[i * 2];
        mic_rms = std::sqrt(energy / 480);
        if (followup_after && esp_timer_get_time() >= followup_after) {
            if (wake_enabled && connected && !request_id && !held && !output_active) begin_recording(true, true);
            else followup_after = 0;
        }
        if (held && esp_timer_get_time() >= capture_after && captured + 960 <= INPUT_CAPACITY) {
            // Keep the validated 24 kHz codec clock; send one microphone channel.
            // Only retain/upload audio after KEY or a locally recognized wake word.
            for (int i = 0; i < 480; ++i) {
                auto sample = static_cast<uint16_t>(stereo[i * 2]);
                input[captured++] = sample & 255; input[captured++] = sample >> 8;
            }
            if (captured == INPUT_CAPACITY) { held = false; released = true; phase = "waiting"; }
            if (automatic && held) {
                auto end = endpoint.step(vad_process(vad, mono, 16000, 20) == VAD_SPEECH);
                if (end == WakeEndpoint::Send) { held = false; released = true; phase = "waiting"; }
                else if (end == WakeEndpoint::Cancel) cancel();
            }
        }
        if (can_wake() && !wake_detector_feed(mono, wake_epoch)) { ++wake_dropped; ++wake_epoch; }
        xSemaphoreGive(gate);
    }
}
static void playback_task(void *) {
    int16_t stereo[480 * 2];
    while (true) {
        memset(stereo, 0, sizeof(stereo));
        xSemaphoreTake(gate, portMAX_DELAY);
        uint32_t id = output_id;
        uint32_t cue_id = request_id;
        bool cue_finished = false;
        size_t count = output_active ? std::min(buffered / 2, size_t(480)) : 0;
        for (size_t i = 0; i < count; ++i) {
            uint16_t value = output[read_pos]; read_pos = (read_pos + 1) % OUTPUT_CAPACITY;
            value |= uint16_t(output[read_pos]) << 8; read_pos = (read_pos + 1) % OUTPUT_CAPACITY;
            stereo[2 * i] = stereo[2 * i + 1] = static_cast<int16_t>(value);
        }
        buffered -= count * 2; played_bytes += count * 2;
        if (beep_remaining && !output_active) {
            for (int i = 0; i < 480 && beep_remaining; ++i, --beep_remaining) {
                unsigned pos = CUE_SAMPLES - beep_remaining;
                bool tone = pos < 2880 || pos >= 3840;
                unsigned local = pos >= 3840 ? pos - 3840 : pos;
                float envelope = tone ? std::min(1.0f, std::min(local / 240.0f, (2880 - local) / 240.0f)) : 0;
                float frequency = pos < 2880 ? 660.0f : 880.0f;
                stereo[2 * i] = stereo[2 * i + 1] = int16_t(8000 * envelope * std::sin(local * frequency * 6.2831853f / 24000));
            }
            cue_finished = beep_remaining == 0;
        }
        bool finished = output_active && output_end && buffered == 0;
        if (finished) output_end = false;
        xSemaphoreGive(gate);
        if (esp_codec_dev_write(speaker, stereo, sizeof(stereo)) != ESP_CODEC_DEV_OK) {
            xSemaphoreTake(gate, portMAX_DELAY); cancel(); phase = "codec_error"; xSemaphoreGive(gate);
            vTaskDelay(pdMS_TO_TICKS(100)); continue;
        }
        if (cue_finished) {
            xSemaphoreTake(gate, portMAX_DELAY);
            if (automatic && held && request_id == cue_id) {
                ++wake_cues; capture_after = esp_timer_get_time() + 120000;
            }
            xSemaphoreGive(gate);
        }
        if (finished) {
            // Drain DMA before telling the PC that audible playback has finished.
            memset(stereo, 0, sizeof(stereo));
            for (int i = 0; i < 3; ++i) esp_codec_dev_write(speaker, stereo, sizeof(stereo));
            xSemaphoreTake(gate, portMAX_DELAY);
            if (output_active && id == output_id) {
                bool again = output_continue && automatic && wake_enabled && connected;
                clear_output(); phase = "idle"; request_id = 0; automatic = false;
                if (again) followup_after = esp_timer_get_time() + 500000;
                ++wake_epoch; wake_after = esp_timer_get_time() + 1000000;
                remember_cancel(id); emit("voice.played", id);
            }
            xSemaphoreGive(gate);
        }
    }
}
void voice_audio_init(VoiceSender sender) {
    send_packet = sender; gate = xSemaphoreCreateMutex(); events = xQueueCreate(16, sizeof(Event));
    input = static_cast<uint8_t *>(heap_caps_malloc(INPUT_CAPACITY, MALLOC_CAP_SPIRAM));
    output = static_cast<uint8_t *>(heap_caps_malloc(OUTPUT_CAPACITY, MALLOC_CAP_SPIRAM));
    assert(gate && events && input && output);
    gpio_config_t buttons{}; buttons.pin_bit_mask = (1ULL << 0) | (1ULL << 18);
    buttons.mode = GPIO_MODE_INPUT; buttons.pull_up_en = GPIO_PULLUP_ENABLE; ESP_ERROR_CHECK(gpio_config(&buttons));
    set_codec_board_type("S3_RLCD_4_2");
    codec_init_cfg_t audio{}; audio.in_mode = audio.out_mode = CODEC_I2S_MODE_TDM;
    audio.in_use_tdm = false; audio.reuse_dev = false;
    if (init_codec(&audio) != 0) { phase = "codec_error"; return; }
    speaker = get_playback_handle(); microphone = get_record_handle();
    esp_codec_dev_sample_info_t format{}; format.sample_rate = 24000; format.channel = 2; format.bits_per_sample = 16;
    if (!speaker || !microphone || esp_codec_dev_open(speaker, &format) != ESP_CODEC_DEV_OK ||
        esp_codec_dev_open(microphone, &format) != ESP_CODEC_DEV_OK) { phase = "codec_error"; return; }
    if (nvs_flash_init() == ESP_OK && nvs_open("desk_audio", NVS_READWRITE, &preferences) == ESP_OK) {
        preferences_ready = true;
        uint8_t saved = 70; if (nvs_get_u8(preferences, "volume", &saved) == ESP_OK && saved <= 100) volume = saved;
    }
    esp_codec_dev_set_out_vol(speaker, volume); esp_codec_dev_set_out_mute(speaker, false);
    esp_codec_dev_set_in_gain(microphone, 24);
    vad = vad_create(VAD_MODE_2);
    wake_capable = vad && wake_detector_init(on_wake);
    xTaskCreate(record_task, "voice_record", 6144, nullptr, 5, nullptr);
    xTaskCreate(playback_task, "voice_play", 4096, nullptr, 5, nullptr);
}
void voice_audio_tick(bool usb_online) {
    xSemaphoreTake(gate, portMAX_DELAY);
    if (connected != usb_online) { ++wake_epoch; wake_after = esp_timer_get_time() + 1000000; }
    connected = usb_online;
    if ((!connected || (request_id && esp_timer_get_time() - started > 180000000)) && (request_id || held || released || output_active || followup_after)) cancel();
    xSemaphoreGive(gate);
    Event event;
    while (xQueueReceive(events, &event, 0)) {
        char text[192]; snprintf(text, sizeof(text), "{\"type\":\"%s\",\"streamId\":%lu,\"sampleRate\":24000,\"automatic\":%s,\"continuation\":%s}", event.type, (unsigned long)event.id, event.automatic ? "true" : "false", event.continuation ? "true" : "false");
        send_packet(reinterpret_cast<uint8_t *>(text), strlen(text));
    }
    for (int block = 0; block < 8; ++block) {
        uint8_t packet[972];
        xSemaphoreTake(gate, portMAX_DELAY);
        size_t size = ready ? std::min(captured - uploaded, size_t(960)) : 0;
        uint32_t id = request_id;
        if (size) {
            memcpy(packet, "DESK\x01\x02\0\0", 8);
            for (int i = 0; i < 4; ++i) packet[8 + i] = id >> (8 * i);
            memcpy(packet + 12, input + uploaded, size); uploaded += size;
        }
        bool ended = released && ready && uploaded == captured;
        if (ended) { released = ready = false; emit("voice.end", id); }
        xSemaphoreGive(gate);
        if (!size) break;
        if (!send_packet(packet, size + 12)) {
            xSemaphoreTake(gate, portMAX_DELAY); cancel(); xSemaphoreGive(gate); break;
        }
    }
}
bool voice_audio_receive(const uint8_t *payload, size_t length) {
    if (length >= 12 && memcmp(payload, "DESK\x01\x02\0\0", 8) == 0) {
        uint32_t id = u32(payload + 8); size_t size = length - 12;
        if (!size || size % 2) return true;
        xSemaphoreTake(gate, portMAX_DELAY);
        if (!output_active || id != output_id) { xSemaphoreGive(gate); return true; }
        if (size > OUTPUT_CAPACITY - buffered) { xSemaphoreGive(gate); return false; }
        for (size_t i = 0; i < size; ++i) { output[write_pos] = payload[12 + i]; write_pos = (write_pos + 1) % OUTPUT_CAPACITY; }
        buffered += size; xSemaphoreGive(gate); return true;
    }
    auto root = cJSON_ParseWithLength(reinterpret_cast<const char *>(payload), length);
    auto type = root ? cJSON_GetObjectItemCaseSensitive(root, "type") : nullptr;
    auto stream = root ? cJSON_GetObjectItemCaseSensitive(root, "streamId") : nullptr;
    if (cJSON_IsString(type) && strcmp(type->valuestring, "device.wake") == 0) {
        auto enabled = cJSON_GetObjectItemCaseSensitive(root, "enabled");
        if (cJSON_IsBool(enabled)) {
            xSemaphoreTake(gate, portMAX_DELAY);
            bool next = wake_capable && cJSON_IsTrue(enabled);
            if (next != wake_enabled) {
                wake_enabled = next; ++wake_epoch; wake_after = esp_timer_get_time() + 1000000;
                if (!next) { output_continue = false; if ((automatic && held) || followup_after) cancel(); }
            }
            xSemaphoreGive(gate);
        }
        cJSON_Delete(root); return true;
    }
    if (cJSON_IsString(type) && strcmp(type->valuestring, "device.volume") == 0) {
        auto request = cJSON_GetObjectItemCaseSensitive(root, "requestId");
        auto value = cJSON_GetObjectItemCaseSensitive(root, "value");
        bool valid_id = cJSON_IsString(request) && strlen(request->valuestring) == 32;
        if (valid_id) for (int i = 0; i < 32; ++i) if (!strchr("0123456789abcdef", request->valuestring[i])) valid_id = false;
        if (valid_id) {
            bool ok = false; int target = cJSON_IsNumber(value) ? value->valueint : -1;
            xSemaphoreTake(gate, portMAX_DELAY);
            if (speaker && preferences_ready && target >= 0 && target <= 100 && value->valuedouble == target) {
                uint8_t previous = volume;
                if (target == volume) ok = true;
                else if (esp_codec_dev_set_out_vol(speaker, target) == ESP_CODEC_DEV_OK) {
                    ok = nvs_set_u8(preferences, "volume", target) == ESP_OK && nvs_commit(preferences) == ESP_OK;
                    if (ok) volume = target; else esp_codec_dev_set_out_vol(speaker, previous);
                }
            }
            int actual = volume; xSemaphoreGive(gate);
            char response[220]; snprintf(response, sizeof(response), "{\"type\":\"device.volume.result\",\"requestId\":\"%s\",\"ok\":%s,\"volume\":%d,\"error\":\"Volume could not be saved\"}", request->valuestring, ok ? "true" : "false", actual);
            send_packet(reinterpret_cast<uint8_t *>(response), strlen(response));
        }
        cJSON_Delete(root); return true;
    }
    if (cJSON_IsString(type) && cJSON_IsNumber(stream) && stream->valuedouble >= 0 && stream->valuedouble <= UINT32_MAX) {
        uint32_t id = static_cast<uint32_t>(stream->valuedouble);
        xSemaphoreTake(gate, portMAX_DELAY);
        if (strcmp(type->valuestring, "voice.ready") == 0 && id == request_id && (held || released)) ready = true;
        if (strcmp(type->valuestring, "voice.output") == 0) {
            // Local interruption must not resurrect the canceled answer.
            if (!held && !was_canceled(id) && (!request_id || id == request_id)) { clear_output(); output_id = id; output_active = true; phase = "playing"; played_bytes = 0; }
        }
        if (strcmp(type->valuestring, "voice.audioEnd") == 0 && output_active && id == output_id) {
            output_end = true;
            output_continue = automatic && cJSON_IsTrue(cJSON_GetObjectItemCaseSensitive(root, "continueListening"));
        }
        if (strcmp(type->valuestring, "voice.cancelled") == 0 && (id == request_id || ((output_active || followup_after) && id == output_id))) {
            remember_cancel(id); request_id = 0;
            held = ready = released = automatic = false; captured = uploaded = 0; clear_output(); phase = "idle";
            beep_remaining = 0; followup_after = 0; ++wake_epoch; wake_after = esp_timer_get_time() + 1000000;
        }
        xSemaphoreGive(gate);
    }
    cJSON_Delete(root); return true;
}
void voice_audio_status(char *buffer, size_t capacity) {
    xSemaphoreTake(gate, portMAX_DELAY);
    snprintf(buffer, capacity, ",\"voice\":\"%s\",\"micRms\":%lu,\"recordedBytes\":%u,\"playedBytes\":%lu,\"volume\":%u,\"wakeCapable\":%s,\"wakeEnabled\":%s,\"wakeCount\":%lu,\"wakeCues\":%lu,\"followupCount\":%lu,\"wakeDropped\":%lu,\"wakeMaxUs\":%lu", phase, (unsigned long)mic_rms, unsigned(captured), (unsigned long)played_bytes, unsigned(volume), wake_capable ? "true" : "false", wake_enabled ? "true" : "false", (unsigned long)wake_count, (unsigned long)wake_cues, (unsigned long)followup_count, (unsigned long)wake_dropped, (unsigned long)wake_detector_max_us());
    xSemaphoreGive(gate);
}
