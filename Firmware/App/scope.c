#include "scope.h"
#include "board_config.h"
#ifdef MOTOR_SIM
#include "commutation.h"
#endif

volatile scope_ctl_t g_scope;
scope_sample_t g_scope_buf[SCOPE_N];

static uint32_t s_div, s_i, s_prev_step = SCOPE_STEP_NONE;
static bool s_trig;

void scope_init(void)
{
    g_scope.magic = SCOPE_MAGIC; g_scope.n = SCOPE_N; g_scope.rate_hz = PWM_FREQ_HZ;
    g_scope.arm = 0u; g_scope.decim = 1u; g_scope.trig = SCOPE_TRIG_NOW;
    g_scope.done = 0u; g_scope.count = 0u; g_scope.seq = 0u;
    s_div = 0u; s_i = 0u; s_trig = false;
}


#ifdef MOTOR_SIM
static volatile uint32_t s_sim_hz = 50u, s_sim_vbus = 12000u, s_sim_ma = 5000u, s_sim_duty = 400u;

void scope_sim_set(uint32_t hz, uint32_t duty, uint32_t ma, uint32_t vbus_mv)
{
    s_sim_hz = hz; s_sim_duty = duty; s_sim_ma = ma; s_sim_vbus = vbus_mv;
}

static uint16_t ph_counts(uint32_t mv) { return (uint16_t)(mv * VPH_MV_PER_LSB_DEN / VPH_MV_PER_LSB_NUM); }

static void sim_sample(meas_sample_t *o, uint32_t *step, uint32_t *ccr)
{
    static uint32_t t;
    if (s_sim_hz == 0u) {
        for (uint32_t i = 0; i < PHASE_COUNT; i++) { o->bemf[i] = 0u; o->shunt[i] = 0u; }
        o->neutral = 0u;
        *step = SCOPE_STEP_NONE;
        *ccr = 0u;
        t = 0u;
        return;
    }
    const uint32_t vbus = s_sim_vbus, ma = s_sim_ma;
    const uint32_t k = t >> 16, f = t & 0xFFFFu;
    t += (uint32_t)(((uint64_t)s_sim_hz * COMM_STEPS << 16) / PWM_FREQ_HZ);
    if ((t >> 16) >= COMM_STEPS) t -= (uint32_t)COMM_STEPS << 16;
    const comm_step_t *c = comm_step(k);
    uint32_t mv[PHASE_COUNT];
    mv[c->pwm] = vbus;
    mv[c->low] = 0u;
    const uint32_t ramp = (uint32_t)((uint64_t)vbus * f >> 16);
    mv[c->flt] = c->rising ? ramp : vbus - ramp;
    for (uint32_t i = 0; i < PHASE_COUNT; i++) {
        o->bemf[i] = ph_counts(mv[i]);
        o->shunt[i] = 0u;
    }
    o->neutral = (uint16_t)((uint64_t)vbus / 2u * VN_MV_PER_LSB_DEN * NEUTRAL_CORR_DEN / VN_MV_PER_LSB_NUM / NEUTRAL_CORR_NUM);
    const uint32_t tri = (f < 0x8000u ? f : 0x10000u - f) * 1000u >> 16;
    o->shunt[c->low] = (uint16_t)((ma - ma / 10u + ma / 5u * tri / 1000u) * I_MA_PER_LSB_DEN / I_MA_PER_LSB_NUM);
    *step = k;
    *ccr = DUTY_TO_CCR(s_sim_duty);
}
#endif

void scope_isr(const meas_sample_t *s, uint32_t step, uint32_t ccr)
{
#ifdef MOTOR_SIM
    meas_sample_t sim;
    sim_sample(&sim, &step, &ccr);
    s = &sim;
#endif
    const uint32_t prev = s_prev_step;
    s_prev_step = step;
    if (g_scope.arm != 1u) { s_i = 0u; s_div = 0u; s_trig = false; return; }
    if (!s_trig) {
        if (g_scope.trig == SCOPE_TRIG_STEP0 && !(step == 0u && prev != 0u)) return;
        s_trig = true; g_scope.done = 0u;
    }
    const uint32_t d = g_scope.decim;
    if (++s_div < (d ? d : 1u)) return;
    s_div = 0u;
    scope_sample_t *o = &g_scope_buf[s_i];
    o->bemf[0] = s->bemf[0]; o->bemf[1] = s->bemf[1]; o->bemf[2] = s->bemf[2];
    o->neutral = s->neutral;
    o->shunt[0] = s->shunt[0]; o->shunt[1] = s->shunt[1]; o->shunt[2] = s->shunt[2];
    o->ccr_step = (uint16_t)((ccr & 0xFFFu) | ((step & 7u) << 12));
    g_scope.count = ++s_i;
    if (s_i >= SCOPE_N) {
        g_scope.seq++;
        g_scope.done = 1u;
        g_scope.arm = 0u;
        s_i = 0u; s_trig = false;
    }
}
