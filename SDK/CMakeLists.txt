# QuickLook SDK for C and C++
# SPDX-License-Identifier: 0BSD

cmake_minimum_required(VERSION 3.15)
project(quicklook_sdk VERSION 1.0.0 LANGUAGES C CXX)

option(QUICKLOOK_BUILD_EXAMPLES "Build the smoke examples" ON)

# Static library
add_library(quicklook STATIC c/src/quicklook.c)
target_include_directories(quicklook PUBLIC c/include)

# DLL: QuickLookSDK.dll, for languages that load the C ABI at runtime
add_library(quicklook_shared SHARED c/src/quicklook.c)
set_target_properties(quicklook_shared PROPERTIES OUTPUT_NAME QuickLookSDK)
target_include_directories(quicklook_shared PUBLIC c/include)
target_compile_definitions(quicklook_shared PRIVATE QUICKLOOK_BUILD PUBLIC QUICKLOOK_SHARED)

if(WIN32)
    target_link_libraries(quicklook PUBLIC advapi32)
    target_link_libraries(quicklook_shared PRIVATE advapi32)
endif()

# Header-only C++ wrapper on top of the static library
add_library(quicklook_cpp INTERFACE)
target_include_directories(quicklook_cpp INTERFACE cpp/include)
target_link_libraries(quicklook_cpp INTERFACE quicklook)
target_compile_features(quicklook_cpp INTERFACE cxx_std_17)

if(MSVC)
    target_compile_options(quicklook PRIVATE /W4)
    target_compile_options(quicklook_shared PRIVATE /W4)
endif()

if(QUICKLOOK_BUILD_EXAMPLES)
    # The C example compiles the single header itself
    add_executable(quicklook_smoke_c c/examples/smoke.c)
    target_include_directories(quicklook_smoke_c PRIVATE c/include)

    add_executable(quicklook_smoke_cpp cpp/examples/smoke.cpp)
    target_link_libraries(quicklook_smoke_cpp PRIVATE quicklook_cpp)

    if(WIN32)
        target_link_libraries(quicklook_smoke_c PRIVATE advapi32)
    endif()
    if(MSVC)
        target_compile_options(quicklook_smoke_c PRIVATE /W4)
        target_compile_options(quicklook_smoke_cpp PRIVATE /W4)
    endif()
endif()
