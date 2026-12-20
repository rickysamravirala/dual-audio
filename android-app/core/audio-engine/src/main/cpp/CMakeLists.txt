cmake_minimum_required(VERSION 3.22.1)
project(dualaudio_oboe)

set(CMAKE_CXX_STANDARD 17)
set(CMAKE_CXX_STANDARD_REQUIRED ON)

find_package(oboe REQUIRED CONFIG)

add_library(dualaudio_oboe SHARED
    jni/oboe_jni.cpp
    player/OboePlayer.cpp
    jitter/JitterBuffer.cpp
)

target_include_directories(dualaudio_oboe PRIVATE
    ${CMAKE_CURRENT_SOURCE_DIR}
    ${CMAKE_CURRENT_SOURCE_DIR}/player
    ${CMAKE_CURRENT_SOURCE_DIR}/jitter
)

target_compile_definitions(dualaudio_oboe PRIVATE OBOE_ENABLE_LOGGING=0)
target_link_libraries(dualaudio_oboe
    oboe::oboe
    log
    android
)
