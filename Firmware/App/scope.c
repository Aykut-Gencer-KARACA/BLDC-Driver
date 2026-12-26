#include "scope.h"
#include "board_config.h"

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


void scope_isr(const meas_sample_t *s, uint32_t step, uint32_t ccr)
{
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
