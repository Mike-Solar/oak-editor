// Transfer 10-bit test clips as half floats when the CPU supports F16C.
// Keep the F32 path for other hardware. These synthetic rows are even-width.
#include <immintrin.h>

__attribute__((target("avx,f16c")))
static void pack_half(const float *src, void *dst, size_t n) {
    for (size_t i = 0; i < n; i += 8) {
        __m128i values = _mm256_cvtps_ph(_mm256_loadu_ps(src + i), _MM_FROUND_TO_NEAREST_INT);
        _mm_storeu_si128((__m128i *)dst + i / 8, values);
    }
}

__attribute__((target("avx,f16c")))
static bool verify_half(void) {
    float ramp[1024];
    uint16_t half[1024];
    for (int i = 0; i < 1024; i++) ramp[i] = i / 1023.0f;
    pack_half(ramp, half, 1024);
    for (int i = 0; i < 1024; i++)
        if ((int)(_cvtsh_ss(half[i]) * 1023 + .5f) != i) return false;
    return true;
}
