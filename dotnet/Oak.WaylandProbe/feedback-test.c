// Exercise backpressure without a display. A full queue must return before
// acquiring a swapchain or dereferencing the dummy frame.
#define _POSIX_C_SOURCE 200809L
#include <assert.h>
#include <wayland-client.h>

static int result, calls;
static int pending(struct wl_display *display, struct wl_event_queue *queue) {
    (void)display;
    (void)queue;
    ++calls;
    return result;
}
#define wl_display_dispatch_queue_pending pending
#include "gpu.c"

int main(void) {
    struct gpu_plane plane = {0};
    struct feedback *f = &plane.feedback;
    const size_t n = sizeof(f->pending) / sizeof(f->pending[0]);
    assert(!feedback_full(f));
    for (size_t i = 0; i < n; i++)
        f->pending[i] = (struct wp_presentation_feedback *)&plane;
    assert(feedback_full(f));
    float pixel = 0;
    assert(gpu_preview(&plane, &pixel, 640, 360, 1, 42) == 2);
    assert(calls == 1 && !f->requested && !f->last_presented_tag);
    result = -1;
    assert(gpu_preview(&plane, &pixel, 640, 360, 1, 42) == 1);
    assert(calls == 2);
    for (size_t i = 0; i < n; i++) {
        struct wp_presentation_feedback *saved = f->pending[i];
        f->pending[i] = NULL;
        assert(!feedback_full(f));
        f->pending[i] = saved;
    }
    puts("FEEDBACK_BACKPRESSURE_OK");
}
