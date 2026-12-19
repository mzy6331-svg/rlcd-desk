#pragma once
#include <cstddef>
#include <cstdint>

// All public functions are called by the display task. Network callbacks only
// assemble frames into a protected latest-frame mailbox.
void wifi_display_init();
bool wifi_display_take(uint8_t *frame);
void wifi_display_heartbeat(const char *json);
bool wifi_display_connected();
const char *wifi_display_status();
// Returns a non-secret status code. Successful configuration takes effect on reboot.
const char *wifi_display_configure(const uint8_t *json, size_t length);
