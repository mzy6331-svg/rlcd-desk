#pragma once
#include <cstdint>

using WakeCallback = void (*)(uint32_t epoch);
bool wake_detector_init(WakeCallback callback);
// Exactly 20 ms of 16 kHz mono; never waits for inference.
bool wake_detector_feed(const int16_t *samples, uint32_t epoch);
uint32_t wake_detector_max_us();

// Keep the existing 24 kHz stereo codec clock. Low-pass then resample 3:2.
class WakeResampler {
    int16_t previous = 0;
public:
    constexpr void process(const int16_t *stereo, int16_t *mono) {
        for (int i = 0; i < 160; ++i) {
            int a = stereo[6 * i], b = stereo[6 * i + 2], c = stereo[6 * i + 4];
            mono[2 * i] = (previous + 2 * a + b) / 4;
            mono[2 * i + 1] = (a + 3 * b + 3 * c + (i == 159 ? c : stereo[6 * i + 6])) / 8;
            previous = c;
        }
    }
};

class WakeEndpoint {
    unsigned elapsed = 0, speech = 0, silence = 0;
    unsigned idle_limit = 5000;
    bool heard = false;
public:
    enum Result { Listening, Send, Cancel };
    constexpr void reset(unsigned idle_ms = 5000) { elapsed = speech = silence = 0; heard = false; idle_limit = idle_ms; }
    constexpr Result step(bool is_speech) {
        elapsed += 20;
        if (is_speech) { speech += 20; silence = 0; if (speech >= 100) heard = true; }
        else { silence += 20; if (!heard) speech = 0; }
        if (heard && (silence >= 1000 || elapsed >= 30000)) return Send;
        if (!heard && elapsed >= idle_limit) return Cancel;
        return Listening;
    }
};
