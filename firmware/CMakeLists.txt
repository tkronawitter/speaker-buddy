cmake_minimum_required(VERSION 3.16)

# Bench build (#74): configured with -D SPEAKER_BUDDY_BENCH=1 together with sdkconfig.bench (see the
# ci workflow). Its version is git describe plus -bench, so the startup screen and the fw line tell
# it from a release image. A PROJECT_VER set here replaces IDF's own git describe, so it runs here.
if(SPEAKER_BUDDY_BENCH)
    execute_process(
        COMMAND git describe --always --tags --dirty
        WORKING_DIRECTORY ${CMAKE_CURRENT_LIST_DIR}
        OUTPUT_VARIABLE bench_describe
        OUTPUT_STRIP_TRAILING_WHITESPACE
        RESULT_VARIABLE bench_describe_result)
    if(NOT bench_describe_result EQUAL 0 OR bench_describe STREQUAL "")
        set(bench_describe "unknown")
    endif()
    set(PROJECT_VER "${bench_describe}-bench")
endif()

include($ENV{IDF_PATH}/tools/cmake/project.cmake)
project(speaker_buddy)
