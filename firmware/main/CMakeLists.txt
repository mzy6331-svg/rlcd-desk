if(DESK_MODE STREQUAL "usb")
    set(DESK_SOURCE "usb_dashboard.cpp")
    set(DESK_ARTWORK "usb_waiting.bin")
    set(DESK_NETWORK "wifi_display.cpp" "voice_audio.cpp" "wake_detector.cpp" "../../tests/firmware_wake_checks.cpp")
else()
    set(DESK_SOURCE "selftest.cpp")
    set(DESK_ARTWORK "selftest.bin")
endif()
idf_component_register(SRCS "${DESK_SOURCE}" "waveshare_display.cpp" ${DESK_NETWORK}
    INCLUDE_DIRS "." "../../vendor/waveshare-factory/components/port_bsp"
    REQUIRES esp_lcd esp_driver_gpio esp_driver_spi esp_driver_i2c esp_timer codec_board esp_psram esp_driver_usb_serial_jtag esp_wifi esp_netif nvs_flash json esp_websocket_client esp-sr
    EMBED_FILES "${DESK_ARTWORK}")
