#include "commutation.h"
#include "pwm.h"

static const comm_step_t s_tab[COMM_STEPS] = {
    { PHASE_A, PHASE_B, PHASE_C, false },
    { PHASE_A, PHASE_C, PHASE_B, true  },
    { PHASE_B, PHASE_C, PHASE_A, false },
    { PHASE_B, PHASE_A, PHASE_C, true  },
    { PHASE_C, PHASE_A, PHASE_B, false },
    { PHASE_C, PHASE_B, PHASE_A, true  },
};

static volatile uint32_t s_cur;

const comm_step_t *comm_step(uint32_t idx) { return &s_tab[idx % COMM_STEPS]; }

static void stage(uint32_t idx)
{
    const comm_step_t *s = &s_tab[idx];
    pwm_phase_t m[PHASE_COUNT];
    m[s->pwm] = PWM_PH_PWM;
    m[s->low] = PWM_PH_LOW;
    m[s->flt] = PWM_PH_FLOAT;
    pwm_stage(m[PHASE_A], m[PHASE_B], m[PHASE_C]);
}

void comm_start(uint32_t idx)
{
    idx %= COMM_STEPS;
    stage(idx);
    pwm_commit();
    s_cur = idx;
    stage((idx + 1u) % COMM_STEPS);
}

uint32_t comm_advance(void)
{
    pwm_commit();
    const uint32_t n = (s_cur + 1u) % COMM_STEPS;
    s_cur = n;
    stage((n + 1u) % COMM_STEPS);
    return n;
}

uint32_t comm_current(void) { return s_cur; }

void comm_stop(void)
{
    pwm_stage(PWM_PH_FLOAT, PWM_PH_FLOAT, PWM_PH_FLOAT);
    pwm_commit();
}
