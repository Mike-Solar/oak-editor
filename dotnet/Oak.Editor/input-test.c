// Fixed smoke-test sequence, restricted to the test's private KWin process.
#define _GNU_SOURCE
#include <linux/input-event-codes.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <sys/socket.h>
#include <unistd.h>
#include "fake-input.h"

static struct org_kde_kwin_fake_input *input;
static void added(void *data, struct wl_registry *registry, uint32_t name,
                  const char *interface, uint32_t version) {
    if (version >= 5 && !strcmp(interface, org_kde_kwin_fake_input_interface.name))
        input = wl_registry_bind(registry, name, &org_kde_kwin_fake_input_interface, 5);
}
static void removed(void *data, struct wl_registry *registry, uint32_t name) {}
static const struct wl_registry_listener listener = { added, removed };

static int point(const char *label) {
    char line[1024], name[32];
    int x, y;
    while (fgets(line, sizeof line, stdin)) {
        if (sscanf(line, "INPUT %31s %d %d", name, &x, &y) != 3) continue;
        if (strcmp(name, label)) return 0;
        org_kde_kwin_fake_input_pointer_motion_absolute(input, wl_fixed_from_int(x), wl_fixed_from_int(y));
        return 1;
    }
    return 0;
}

int main(int argc, char **argv) {
    if (argc != 2) return 1;
    struct wl_display *display = wl_display_connect("oak-editor-input");
    if (!display) return 2;
    struct ucred peer;
    socklen_t len = sizeof peer;
    if (getsockopt(wl_display_get_fd(display), SOL_SOCKET, SO_PEERCRED, &peer, &len)
        || peer.pid != atoi(argv[1]) || peer.uid != getuid()) return 3;
    struct wl_registry *registry = wl_display_get_registry(display);
    wl_registry_add_listener(registry, &listener, NULL);
    if (wl_display_roundtrip(display) < 0 || !input) return 4;
    org_kde_kwin_fake_input_authenticate(input, "Oak test", "Virtual timeline interaction");
    org_kde_kwin_fake_input_pointer_motion(input, wl_fixed_from_int(1), 0);
    if (wl_display_roundtrip(display) < 0) return 5;
    const char *steps[] = {"target", "ruler", "cut", "wheel", "vertical", "undo",
                           "select", "extend", "drag", "drop", "restore",
                           "cancel-drag", "escape", "single", "overlap", "reject"};
    for (size_t i = 0; i < sizeof steps / sizeof *steps; ++i) {
        if (!point(steps[i]) || wl_display_roundtrip(display) < 0) return 6;
        usleep(60000);
        if (i == 8 || i == 11 || i == 14) {
            org_kde_kwin_fake_input_button(input, BTN_LEFT, WL_POINTER_BUTTON_STATE_PRESSED);
            if (wl_display_roundtrip(display) < 0) return 8;
            usleep(60000);
            org_kde_kwin_fake_input_pointer_motion(input, wl_fixed_from_int(48), 0);
        } else if (i == 12) {
            org_kde_kwin_fake_input_keyboard_key(input, KEY_ESC, WL_KEYBOARD_KEY_STATE_PRESSED);
            org_kde_kwin_fake_input_keyboard_key(input, KEY_ESC, WL_KEYBOARD_KEY_STATE_RELEASED);
            if (wl_display_roundtrip(display) < 0) return 9;
            usleep(60000);
            org_kde_kwin_fake_input_button(input, BTN_LEFT, WL_POINTER_BUTTON_STATE_RELEASED);
        } else if (i == 9 || i == 15) {
            if (i == 9) {
                org_kde_kwin_fake_input_axis(input, WL_POINTER_AXIS_HORIZONTAL_SCROLL, wl_fixed_from_int(90));
                if (wl_display_roundtrip(display) < 0) return 10;
                usleep(60000);
            }
            org_kde_kwin_fake_input_button(input, BTN_LEFT, WL_POINTER_BUTTON_STATE_RELEASED);
        } else if (i < 2 || i == 6 || i == 7 || i == 13) {
            if (i == 7 || i == 13) org_kde_kwin_fake_input_keyboard_key(input, KEY_LEFTCTRL, WL_KEYBOARD_KEY_STATE_PRESSED);
            org_kde_kwin_fake_input_button(input, BTN_LEFT, WL_POINTER_BUTTON_STATE_PRESSED);
            org_kde_kwin_fake_input_button(input, BTN_LEFT, WL_POINTER_BUTTON_STATE_RELEASED);
            if (i == 7 || i == 13) org_kde_kwin_fake_input_keyboard_key(input, KEY_LEFTCTRL, WL_KEYBOARD_KEY_STATE_RELEASED);
        } else if (i == 3) {
            org_kde_kwin_fake_input_axis(input, WL_POINTER_AXIS_HORIZONTAL_SCROLL, wl_fixed_from_int(90));
        } else if (i == 4) {
            org_kde_kwin_fake_input_axis(input, WL_POINTER_AXIS_VERTICAL_SCROLL, wl_fixed_from_int(30));
        } else {
            uint32_t key = i == 2 ? KEY_K : KEY_Z;
            org_kde_kwin_fake_input_keyboard_key(input, KEY_LEFTCTRL, WL_KEYBOARD_KEY_STATE_PRESSED);
            org_kde_kwin_fake_input_keyboard_key(input, key, WL_KEYBOARD_KEY_STATE_PRESSED);
            org_kde_kwin_fake_input_keyboard_key(input, key, WL_KEYBOARD_KEY_STATE_RELEASED);
            org_kde_kwin_fake_input_keyboard_key(input, KEY_LEFTCTRL, WL_KEYBOARD_KEY_STATE_RELEASED);
        }
        if (wl_display_roundtrip(display) < 0) return 7;
    }
    while (fgets((char[1024]){0}, 1024, stdin)) {}
    org_kde_kwin_fake_input_destroy(input);
    wl_registry_destroy(registry);
    wl_display_disconnect(display);
    return 0;
}
