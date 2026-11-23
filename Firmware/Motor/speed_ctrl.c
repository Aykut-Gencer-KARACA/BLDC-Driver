#include "speed_ctrl.h"
#include <stdbool.h>
#include "board_config.h"

#define U  1000000

volatile spd_gains_t g_spd_gains = { SPD_KP_MILLI, SPD_KI_MICRO };

static int32_t s_int;

static int32_t clamp(int32_t v, int32_t lo, int32_t hi) { return v < lo ? lo : (v > hi ? hi : v); }

void spd_reset(uint32_t duty_now)
{
    s_int = clamp((int32_t)duty_now, DUTY_MIN_PERMILLE, DUTY_MAX_PERMILLE) * U;
}

uint32_t spd_step(uint32_t target, uint32_t rpm, uint32_t duty_actual)
{
    int32_t err = (int32_t)target - (int32_t)rpm;
    err = clamp(err, -20000, 20000);

    const int32_t kp = clamp(g_spd_gains.kp_milli, 0, SPD_KP_MILLI_MAX);
    const int32_t ki = clamp(g_spd_gains.ki_micro, 0, SPD_KI_MICRO_MAX);
    const int32_t p = err * kp / 1000;
    const int32_t out_unsat = s_int / U + p;
    const bool sat_hi = out_unsat >= (int32_t)DUTY_MAX_PERMILLE, sat_lo = out_unsat <= (int32_t)DUTY_MIN_PERMILLE;
    if (!((sat_hi && err > 0) || (sat_lo && err < 0))) s_int += err * ki;

    const int32_t lead = ((int32_t)duty_actual + SPD_TRACK_PERMILLE) * U;
    if (err > 0 && s_int > lead) s_int = lead;
    s_int = clamp(s_int, DUTY_MIN_PERMILLE * U, DUTY_MAX_PERMILLE * U);

    return (uint32_t)clamp(s_int / U + p, DUTY_MIN_PERMILLE, DUTY_MAX_PERMILLE);
}
