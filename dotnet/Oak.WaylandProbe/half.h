// The uploader accepts even-width RGBA rows, always a multiple of 8 values.
#include <stdbool.h>
#include <stddef.h>
#include <stdint.h>

#if defined(__x86_64__)
#include <immintrin.h>

__attribute__((target("avx,f16c")))
static void pack_half(const float *src, void *dst, size_t n) {
    for (size_t i = 0; i < n; i += 8) {
        __m128i values = _mm256_cvtps_ph(_mm256_loadu_ps(src + i), _MM_FROUND_TO_NEAREST_INT);
        _mm_storeu_si128((__m128i *)dst + i / 8, values);
    }
}

static bool can_pack_half(void) {
    return __builtin_cpu_supports("f16c") && __builtin_cpu_supports("avx");
}

#define unpack_half _cvtsh_ss

#elif defined(__aarch64__)
#include <arm_neon.h>

// Baseline AArch64 NEON supports float conversion without FP16 arithmetic.
static bool can_pack_half(void) { return true; }

static void pack_half(const float *src, void *dst, size_t n) {
    for (size_t i = 0; i < n; i += 4) {
        float16x4_t values = vcvt_f16_f32(vld1q_f32(src + i));
        vst1_u16((uint16_t *)dst + i, vreinterpret_u16_f16(values));
    }
}

static float unpack_half(uint16_t bits) {
    return vgetq_lane_f32(vcvt_f32_f16(vreinterpret_f16_u16(vdup_n_u16(bits))), 0);
}
#else
#error "Unsupported preview architecture"
#endif

#if defined(__x86_64__)
__attribute__((target("avx,f16c")))
#endif
static bool verify_half(void) {
    float ramp[1024];
    uint16_t half[1024];
    for (int i = 0; i < 1024; i++) ramp[i] = i / 1023.0f;
    pack_half(ramp, half, 1024);
    for (int i = 0; i < 1024; i++)
        if ((int)(unpack_half(half[i]) * 1023 + .5f) != i) return false;
    return true;
}
