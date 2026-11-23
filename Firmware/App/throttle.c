#include "throttle.h"
#include "board_config.h"

#define DEAD_ON   THROTTLE_DEADBAND_PERMILLE
#define DEAD_OFF  (THROTTLE_DEADBAND_PERMILLE + 10u)
#define FILT_SHIFT 3u

_Static_assert(DEAD_OFF < 200u, "olu bolge makul olmali");
_Static_assert(DUTY_MIN_PERMILLE < DUTY_MAX_PERMILLE, "duty araligi");

static uint32_t s_h[3];
static uint32_t s_filt_x;
static bool s_zero = true;
static bool s_armed;
static uint32_t s_zero_ms;

static uint32_t median3(uint32_t a, uint32_t b, uint32_t c)
{
    if (a > b) { const uint32_t t = a; a = b; b = t; }
    if (b > c) b = c;
    return a > b ? a : b;
}

void thr_init(void)
{
    s_h[0] = s_h[1] = s_h[2] = 0u;
    s_filt_x = 0u;
    s_zero = true;
    s_armed = false;
    s_zero_ms = 0u;
}

void thr_update(uint32_t raw)
{
    if (raw > ADC_FULL_SCALE) raw = ADC_FULL_SCALE;
    s_h[0] = s_h[1]; s_h[1] = s_h[2]; s_h[2] = raw;
    const uint32_t m = median3(s_h[0], s_h[1], s_h[2]);
    s_filt_x = s_filt_x - (s_filt_x >> FILT_SHIFT) + m;

    const uint32_t p = thr_permille();
    if (s_zero) { if (p > DEAD_OFF) s_zero = false; }
    else        { if (p < DEAD_ON)  s_zero = true; }

    if (s_zero) {
        if (s_zero_ms < ARM_ZERO_HOLD_MS) s_zero_ms++;
        if (s_zero_ms >= ARM_ZERO_HOLD_MS) s_armed = true;
    } else {
        s_zero_ms = 0u;
    }
}

uint32_t thr_permille(void)
{
    const uint32_t y = s_filt_x >> FILT_SHIFT;
    return y * 1000u / ADC_FULL_SCALE;
}

bool thr_is_zero(void) { return s_zero; }
bool thr_armed(void) { return s_armed; }

void thr_disarm(void)
{
    s_armed = false;
    s_zero_ms = 0u;
}

uint32_t thr_duty_permille(void)
{
    if (!s_armed || s_zero) return 0u;
    uint32_t p = thr_permille();
    if (p < DEAD_ON) p = DEAD_ON;
    return DUTY_MIN_PERMILLE + (p - DEAD_ON) * (DUTY_MAX_PERMILLE - DUTY_MIN_PERMILLE) / (1000u - DEAD_ON);
}
