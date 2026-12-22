# Plain C without ESP-IDF headers; the same sources build for the host tests in firmware/test/host
idf_component_register(
    SRCS "brightness.c" "clock.c" "format.c" "framer.c" "idle.c" "line.c" "persist.c" "reboot_guard.c" "restore.c" "session.c" "snapshot.c" "splash.c" "view.c"
    INCLUDE_DIRS "include"
)
