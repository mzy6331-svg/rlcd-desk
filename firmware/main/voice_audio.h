#pragma once
#include <cstddef>
#include <cstdint>

using VoiceSender = bool (*)(const uint8_t *, size_t);
void voice_audio_init(VoiceSender sender);
void voice_audio_tick(bool usb_online);
// False means the playback queue is full; keep this packet until space is available.
bool voice_audio_receive(const uint8_t *payload, size_t length);
void voice_audio_status(char *buffer, size_t capacity);
