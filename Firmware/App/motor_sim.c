#include "motor_sim.h"
#ifdef MOTOR_SIM
#include "board_config.h"
#include "command.h"
#include "commutation.h"
#include "motor_sm.h"
#include "scope.h"
#include "speed_ctrl.h"
#include "startup_seq.h"

volatile sim_ctl_t g_sim = { .vbus_mv = 12000u };

int32_t sim_pot_raw(int32_t real)
{
    const uint32_t p = g_sim.pot_set;
    if (p == 0u || real < 0) return real;
    return (int32_t)(((p > 1001u ? 1000u : p - 1u) * ADC_FULL_SCALE) / 1000u);
}

static uint32_t sim_wind_permille(void)
{
    static uint32_t lcg = 12345u, t, gust_x1000 = 1000u;
    static int32_t w_x16;
    if (++t >= 200u) {
        t = 0u;
        lcg = lcg * 1664525u + 1013904223u;
        gust_x1000 = 300u + (lcg >> 16) % 1400u;
    }
    const int32_t goal = (int32_t)(g_sim.wind * 4u * gust_x1000 / 1000u) * 16;
    const int32_t diff = goal - w_x16;
    int32_t d = diff / 300;
    if (d == 0 && diff != 0) d = diff > 0 ? 1 : -1;
    w_x16 += d;
    return (uint32_t)(w_x16 / 16);
}

static uint32_t s_starts;

void sim_step(sim_view_t *v)
{
    const msm_state_t real = (msm_state_t)v->state;
    enum { SIM_OFF, SIM_START, SIM_RUN };
    static uint32_t ph = SIM_OFF, st_ms, st_T, st_acc, st_hold;
    static int32_t rpm_x16;
    static uint32_t duty_now;
    static cmd_src_t last_src = CMD_SRC_POT;
    static uint32_t s_ms;
    s_ms++;
    const cmd_src_t src = cmd_source();
    const uint32_t w = sim_wind_permille();
    g_sim.wind_now = w / 4u;
    uint32_t rpm = (uint32_t)(rpm_x16 / 16);
    uint32_t want = 0u;
    bool forced = false;

    if (real == MSM_FAULT) { g_sim.sweep = 0u; g_sim.rpm = 0u; g_sim.duty = 0u; }
    else if (g_sim.sweep) {
        const uint32_t k0 = s_ms % 20000u, k = k0 < 10000u ? k0 : 20000u - k0;
        want = 100u + k * 750u / 10000u; forced = true;
    } else if (g_sim.rpm) { want = g_sim.duty; forced = true; }
    else if (src == CMD_SRC_RPM) {
        const uint32_t r = cmd_rpm_target();
        if (last_src != CMD_SRC_RPM || ph != SIM_RUN) spd_reset(duty_now);
        want = r ? (ph == SIM_RUN ? spd_step(r, rpm, duty_now) : 1u) : 0u;
    } else want = cmd_duty_permille();
    last_src = src;

    if (forced) { duty_now = want; ph = want ? SIM_RUN : SIM_OFF; }
    else if (ph == SIM_OFF) {
        if (want && rpm >= 600u) { duty_now = rpm / 12u; ph = SIM_RUN; spd_reset(duty_now); }
        else if (want) { ph = SIM_START; st_ms = 0u; st_T = RAMP_STEP_START_US; st_acc = 0u; st_hold = 0u; duty_now = 0u; }
    }
    if (!forced && ph == SIM_START) {
        if (!want) { ph = SIM_OFF; duty_now = 0u; }
        else if (++st_ms <= ALIGN_MS) { duty_now = ALIGN_DUTY_PERMILLE; rpm_x16 = 0; }
        else {
            for (st_acc += 1000u; st_acc >= st_T;) {
                st_acc -= st_T;
                if (st_T > RAMP_STEP_END_US) { st_T = st_T * RAMP_DECAY_PERMILLE / 1000u; if (st_T < RAMP_STEP_END_US) st_T = RAMP_STEP_END_US; }
                else st_hold++;
            }
            duty_now = RAMP_DUTY_PERMILLE;
            rpm_x16 = (int32_t)(60000000u / (st_T * COMM_STEPS * MOTOR_POLE_PAIRS) * 16u);
            if (st_hold > RAMP_HOLD_STEPS) { ph = SIM_RUN; s_starts++; spd_reset(duty_now); }
        }
    } else if (!forced && ph == SIM_RUN) {
        if (want > duty_now) duty_now = (want - duty_now > DUTY_RAMP_UP_PER_MS) ? duty_now + DUTY_RAMP_UP_PER_MS : want;
        else duty_now = (duty_now - want > DUTY_RAMP_DOWN_PER_MS) ? duty_now - DUTY_RAMP_DOWN_PER_MS : want;
        if (!duty_now) ph = SIM_OFF;
    }

    const uint32_t free_rpm = duty_now * 12u;
    const uint32_t goal = (forced && !g_sim.sweep) ? g_sim.rpm : free_rpm * (1000u - w) / 1000u;
    if (forced) rpm_x16 = (int32_t)(goal * 16u);
    else if (ph != SIM_START) {
        const int32_t diff = (int32_t)(goal * 16u) - rpm_x16;
        int32_t d = diff / 150;
        if (d == 0 && diff != 0) d = diff > 0 ? 1 : -1;
        rpm_x16 += d;
    }
    rpm = (uint32_t)(rpm_x16 / 16);
    uint32_t ma = 0u;
    if (duty_now) ma = (forced && !g_sim.sweep) ? g_sim.ma
                     : (500u + 9500u * duty_now / 850u * duty_now / 850u) * (1000u + w) / 1000u;
    const uint32_t vbus = (forced && !g_sim.sweep) ? g_sim.vbus_mv : 12600u - ma / 10u;

    uint32_t hz = rpm * MOTOR_POLE_PAIRS / 60u;
    if (hz < 10u) hz = 10u;
    if (hz > 1000u) hz = 1000u;
    scope_sim_set(rpm ? hz : 0u, duty_now, ma, vbus);
    if (real != MSM_FAULT) v->state = ph == SIM_START ? MSM_STARTING : ph == SIM_RUN ? MSM_RUN : MSM_IDLE;
    v->rpm = rpm;
    v->duty = duty_now;
    v->ma = ma;
    v->vbus_mv = duty_now ? vbus : 0u; v->vbus_valid = duty_now ? 1u : 0u;
    v->starts = s_starts;
}

#endif
