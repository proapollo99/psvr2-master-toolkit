cmake_minimum_required(VERSION 3.20)
project(MRDemo LANGUAGES CXX)

set(CMAKE_CXX_STANDARD 17)
set(CMAKE_CXX_STANDARD_REQUIRED ON)

# OpenXR-Loader direkt aus dem offiziellen Khronos-Repository (feste Version).
include(FetchContent)
set(BUILD_TESTS OFF CACHE BOOL "" FORCE)
set(BUILD_API_LAYERS OFF CACHE BOOL "" FORCE)
set(BUILD_CONFORMANCE_TESTS OFF CACHE BOOL "" FORCE)
set(DYNAMIC_LOADER OFF CACHE BOOL "" FORCE)
FetchContent_Declare(
    OpenXR
    GIT_REPOSITORY https://github.com/KhronosGroup/OpenXR-SDK.git
    GIT_TAG        release-1.1.65
)
FetchContent_MakeAvailable(OpenXR)

add_executable(mr_demo src/main.cpp)
target_include_directories(mr_demo PRIVATE core)  # gemeinsamer Kern von Demo und Layer
target_compile_definitions(mr_demo PRIVATE
    XR_USE_PLATFORM_WIN32 XR_USE_GRAPHICS_API_D3D11 NOMINMAX WIN32_LEAN_AND_MEAN
    _CRT_SECURE_NO_WARNINGS)  # strncpy: Zielpuffer sind genullt, Laenge ist begrenzt
target_link_libraries(mr_demo PRIVATE openxr_loader d3d11 dxgi gdi32)

# OpenVR (Kamerabild) aus dem bereits im Projekt liegenden SDK.
set(OPENVR_DIR "${CMAKE_CURRENT_SOURCE_DIR}/../FoveatedModul/deps/openvr")
target_include_directories(mr_demo SYSTEM PRIVATE "${OPENVR_DIR}/headers")
target_link_libraries(mr_demo PRIVATE "${OPENVR_DIR}/lib/win64/openvr_api.lib")
add_custom_command(TARGET mr_demo POST_BUILD COMMAND ${CMAKE_COMMAND} -E copy_if_different
    "${OPENVR_DIR}/bin/win64/openvr_api.dll" "$<TARGET_FILE_DIR:mr_demo>")
if(MSVC)
    target_link_libraries(mr_demo PRIVATE d3dcompiler)
    target_compile_options(mr_demo PRIVATE /W4 /permissive- /utf-8)
else()
    target_link_libraries(mr_demo PRIVATE d3dcompiler_47)
    target_compile_options(mr_demo PRIVATE -Wall -Wextra -Wno-missing-field-initializers)
    target_link_options(mr_demo PRIVATE -static)
endif()

# OpenXR-API-Layer fuer fremde Spiele (statische Laufzeit: keine Abhaengigkeit vom Spielordner).
if(MSVC)
    foreach(target mr_layer mr_layer_test)
        if(target STREQUAL "mr_layer")
            add_library(${target} SHARED layer/mr_layer.cpp)
        else()
            add_executable(${target} layer/layer_test.cpp)
        endif()
        target_include_directories(${target} PRIVATE core layer)
        target_include_directories(${target} SYSTEM PRIVATE "${OPENVR_DIR}/headers" "${openxr_SOURCE_DIR}/include"
            "${openxr_BINARY_DIR}/include")
        target_compile_definitions(${target} PRIVATE XR_USE_PLATFORM_WIN32 XR_USE_GRAPHICS_API_D3D11
            XR_USE_GRAPHICS_API_D3D12 XR_NO_PROTOTYPES NOMINMAX WIN32_LEAN_AND_MEAN _CRT_SECURE_NO_WARNINGS)
        target_compile_options(${target} PRIVATE /W4 /permissive- /utf-8)
        target_link_libraries(${target} PRIVATE d3d11 d3dcompiler delayimp "${OPENVR_DIR}/lib/win64/openvr_api.lib")
        target_link_options(${target} PRIVATE /DELAYLOAD:openvr_api.dll)
        set_target_properties(${target} PROPERTIES MSVC_RUNTIME_LIBRARY "MultiThreaded")
    endforeach()
    target_link_libraries(mr_layer_test PRIVATE d3d12 dxgi)
    set_target_properties(mr_layer PROPERTIES OUTPUT_NAME XR_APILAYER_mr_region
        RUNTIME_OUTPUT_DIRECTORY "${CMAKE_CURRENT_BINARY_DIR}/layer")
    # Abhaengigkeiten (d3d11, d3dcompiler_47) nur aus System32, nie aus dem Spielordner.
    target_link_options(mr_layer PRIVATE "/EXPORT:xrNegotiateLoaderApiLayerInterface=MrNegotiate" /DEPENDENTLOADFLAG:0x800)
    add_custom_command(TARGET mr_layer POST_BUILD
        COMMAND ${CMAKE_COMMAND} -E copy_if_different "${CMAKE_CURRENT_SOURCE_DIR}/layer/XR_APILAYER_mr_region.json"
            "$<TARGET_FILE_DIR:mr_layer>"
        COMMAND ${CMAKE_COMMAND} -E copy_if_different "${OPENVR_DIR}/bin/win64/openvr_api.dll"
            "$<TARGET_FILE_DIR:mr_layer>")
endif()