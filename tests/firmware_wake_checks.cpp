#include "wake_detector.h"

// Compiled by the real firmware toolchain; these checks emit no device code.
constexpr bool silence_cancels() {
    WakeEndpoint e;
    for (int i = 0; i < 249; ++i) if (e.step(false) != WakeEndpoint::Listening) return false;
    return e.step(false) == WakeEndpoint::Cancel;
}
constexpr bool speech_then_pause_sends() {
    WakeEndpoint e;
    for (int i = 0; i < 30; ++i) if (e.step(true) != WakeEndpoint::Listening) return false;
    for (int i = 0; i < 49; ++i) if (e.step(false) != WakeEndpoint::Listening) return false;
    return e.step(false) == WakeEndpoint::Send;
}
constexpr bool clicks_do_not_send() {
    WakeEndpoint e;
    for (int i = 0; i < 249; ++i) if (e.step(i % 8 == 0) != WakeEndpoint::Listening) return false;
    return e.step(false) == WakeEndpoint::Cancel;
}
constexpr bool short_pauses_and_reset() {
    WakeEndpoint e;
    for (int i = 0; i < 200; ++i) if (e.step(i % 20 < 10) != WakeEndpoint::Listening) return false;
    e.reset();
    for (int i = 0; i < 249; ++i) if (e.step(false) != WakeEndpoint::Listening) return false;
    return e.step(false) == WakeEndpoint::Cancel;
}
constexpr bool continuous_speech_is_bounded() {
    WakeEndpoint e;
    for (int i = 0; i < 1499; ++i) if (e.step(true) != WakeEndpoint::Listening) return false;
    return e.step(true) == WakeEndpoint::Send;
}
constexpr bool followup_has_eight_seconds_and_resets() {
    WakeEndpoint e; e.reset(8000);
    for (int i = 0; i < 399; ++i) if (e.step(false) != WakeEndpoint::Listening) return false;
    if (e.step(false) != WakeEndpoint::Cancel) return false;
    e.reset();
    for (int i = 0; i < 249; ++i) if (e.step(false) != WakeEndpoint::Listening) return false;
    return e.step(false) == WakeEndpoint::Cancel;
}
constexpr bool late_followup_speech_is_not_cut_off() {
    WakeEndpoint e; e.reset(8000);
    for (int i = 0; i < 390; ++i) if (e.step(false) != WakeEndpoint::Listening) return false;
    for (int i = 0; i < 30; ++i) if (e.step(true) != WakeEndpoint::Listening) return false;
    for (int i = 0; i < 49; ++i) if (e.step(false) != WakeEndpoint::Listening) return false;
    return e.step(false) == WakeEndpoint::Send;
}
constexpr bool resample_has_correct_channel_and_bounds() {
    WakeResampler r; int16_t in[960]{}, out[321]{}; out[320] = 12345;
    for (int i = 0; i < 480; ++i) { in[i * 2] = 1000; in[i * 2 + 1] = -32768; }
    r.process(in, out); r.process(in, out);
    for (int i = 0; i < 320; ++i) if (out[i] != 1000) return false;
    return out[320] == 12345;
}
static_assert(silence_cancels(), "No speech must cancel after 5 seconds");
static_assert(speech_then_pause_sends(), "Speech followed by 1 second of silence must send");
static_assert(clicks_do_not_send(), "Short isolated noise must not send an empty question");
static_assert(short_pauses_and_reset(), "Short pauses keep recording and reset clears the old utterance");
static_assert(continuous_speech_is_bounded(), "Continuous speech must stop at 30 seconds");
static_assert(followup_has_eight_seconds_and_resets(), "Follow-up waits 8 seconds and a fresh wake restores 5 seconds");
static_assert(late_followup_speech_is_not_cut_off(), "Speech started before the follow-up deadline must finish normally");
static_assert(resample_has_correct_channel_and_bounds(), "Resampling must produce exactly 320 mono samples");
