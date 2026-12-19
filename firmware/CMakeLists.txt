cmake_minimum_required(VERSION 3.16)
set(EXTRA_COMPONENT_DIRS "${CMAKE_CURRENT_LIST_DIR}/../vendor/waveshare-factory/components/ExternLib/codec_board")
include($ENV{IDF_PATH}/tools/cmake/project.cmake)
# Component Manager resolves SUBST paths. Keep prebuilt archives on the ASCII
# alias too: the Windows Xtensa linker cannot open their resolved Chinese path.
if(CMAKE_HOST_WIN32)
    set(DESK_ASCII_FIRMWARE_DIR "${CMAKE_CURRENT_LIST_DIR}")
    if(NOT DESK_REAL_FIRMWARE_DIR)
        file(REAL_PATH "${CMAKE_CURRENT_LIST_DIR}" DESK_REAL_FIRMWARE_DIR)
    endif()
    # Install after toolchain initialization, which redefines IDF utilities.
    set(CMAKE_PROJECT_INCLUDE "${CMAKE_CURRENT_LIST_DIR}/cmake/ascii_archives.cmake")
endif()
if(DESK_MODE STREQUAL "usb")
    project(rlcd_desk_usb)
else()
    project(rlcd_desk_selftest)
endif()
