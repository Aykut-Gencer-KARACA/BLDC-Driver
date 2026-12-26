#include "measure.h"
#include "stm32f4xx.h"
#include "pwm.h"
#include "timebase.h"

_Static_assert(ADC1_RANK1_CH == AIN_BEMF_A_CH && ADC2_RANK1_CH == AIN_BEMF_B_CH && ADC3_RANK1_CH == AIN_BEMF_C_CH,
               "JDR1 = BEMF A/B/C");
_Static_assert(ADC1_RANK2_CH == AIN_NEUTRAL_CH && ADC2_RANK2_CH == AIN_POT_CH && ADC3_RANK2_CH == AIN_SHUNT_C_CH,
               "JDR2 = notr / pot / sont C");
_Static_assert(ADC1_RANK3_CH == AIN_SHUNT_A_CH && ADC2_RANK3_CH == AIN_SHUNT_B_CH, "JDR3 = sont A / sont B");
_Static_assert(ADC_FULL_SCALE * VPH_MV_PER_LSB_NUM < 0xFFFFFFFFu / 2u, "donusum tasmaz");
_Static_assert(ADC_FULL_SCALE * NEUTRAL_CORR_NUM < 0xFFFFFFFFu / 2u, "duzeltme tasmaz");

static volatile meas_sample_t s_s;
static volatile uint32_t s_lock;

void measure_update(void)
{
    const uint16_t trig = (uint16_t)pwm_trig_next();
    s_lock++;
    __DMB();
    s_s.bemf[PHASE_A] = (uint16_t)ADC1->JDR1;
    s_s.bemf[PHASE_B] = (uint16_t)ADC2->JDR1;
    s_s.bemf[PHASE_C] = (uint16_t)ADC3->JDR1;
    const uint32_t n = ADC1->JDR2;
    s_s.neutral = (uint16_t)n;
    s_s.neutral_ph = (uint16_t)meas_neutral_to_phase(n);
    s_s.pot = (uint16_t)ADC2->JDR2;
    s_s.shunt[PHASE_A] = (uint16_t)ADC1->JDR3;
    s_s.shunt[PHASE_B] = (uint16_t)ADC2->JDR3;
    s_s.shunt[PHASE_C] = (uint16_t)ADC3->JDR2;
    s_s.trig = trig;
    s_s.seq++;
    s_s.t_us = tb_now();
    __DMB();
    s_lock++;
}

const meas_sample_t *measure_latest(void) { return (const meas_sample_t *)&s_s; }

bool measure_copy(meas_sample_t *out)
{
    for (;;) {
        const uint32_t l0 = s_lock;
        __DMB();
        if (l0 & 1u) continue;
        for (int i = 0; i < PHASE_COUNT; i++) { out->bemf[i] = s_s.bemf[i]; out->shunt[i] = s_s.shunt[i]; }
        out->neutral = s_s.neutral; out->neutral_ph = s_s.neutral_ph; out->pot = s_s.pot; out->trig = s_s.trig;
        out->seq = s_s.seq; out->t_us = s_s.t_us;
        __DMB();
        if (s_lock == l0) return out->seq != 0u;
    }
}
