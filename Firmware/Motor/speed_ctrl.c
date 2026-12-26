#include "speed_ctrl.h"
#include <stdbool.h>
#include "motor_cfg.h"

#define U  1000000

volatile spd_gains_t g_spd_gains = { SPD_KP_MILLI, SPD_KI_MICRO };

static int32_t s_int;
static uint32_t s_rpm_f;
static bool s_f_ok;

_Static_assert(SPD_RPM_FILT_SHIFT <= 8u, "rpm filtresi");

static int32_t clamp(int32_t v, int32_t lo, int32_t hi) { return v < lo ? lo : (v > hi ? hi : v); }

void spd_reset(uint32_t duty_now)
{
    s_int = clamp((int32_t)duty_now, (int32_t)g_mcfg.duty_min, DUTY_MAX_PERMILLE) * U;
    s_f_ok = false;
}

uint32_t spd_step(uint32_t target, uint32_t rpm, uint32_t duty_actual)
{
    if (!s_f_ok) { s_rpm_f = rpm << SPD_RPM_FILT_SHIFT; s_f_ok = true; }
    else s_rpm_f = s_rpm_f - (s_rpm_f >> SPD_RPM_FILT_SHIFT) + rpm;
    int32_t err = (int32_t)target - (int32_t)(s_rpm_f >> SPD_RPM_FILT_SHIFT);
    err = clamp(err, -20000, 20000);

    const int32_t kp = clamp(g_spd_gains.kp_milli, 0, SPD_KP_MILLI_MAX);
    const int32_t ki = clamp(g_spd_gains.ki_micro, 0, SPD_KI_MICRO_MAX);
    const int32_t p = err * kp / 1000;
    const int32_t out_unsat = s_int / U + p;
    const bool sat_hi = out_unsat >= (int32_t)DUTY_MAX_PERMILLE, sat_lo = out_unsat <= (int32_t)g_mcfg.duty_min;
    if (!((sat_hi && err > 0) || (sat_lo && err < 0))) s_int += err * ki;

    const int32_t lead = ((int32_t)duty_actual + SPD_TRACK_PERMILLE) * U;
    if (err > 0 && s_int > lead) s_int = lead;
    const int32_t trail = ((int32_t)duty_actual - SPD_TRACK_PERMILLE) * U;   // same limit going down: no wind-down below what the ramp delivers
    if (err < 0 && s_int < trail) s_int = trail;
    s_int = clamp(s_int, (int32_t)g_mcfg.duty_min * U, DUTY_MAX_PERMILLE * U);

    return (uint32_t)clamp(s_int / U + p, (int32_t)g_mcfg.duty_min, DUTY_MAX_PERMILLE);
}
