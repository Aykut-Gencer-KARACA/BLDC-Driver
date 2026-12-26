#include "pwm.h"
#include "irq_lock.h"
#include "stm32f4xx_ll_bus.h"
#include "stm32f4xx_ll_system.h"
#include "stm32f4xx_ll_tim.h"

volatile bool g_pwm_killed;
static volatile bool s_off;
static pwm_trig_t s_trig;
static uint32_t s_vbus_n;

_Static_assert(PWM_ARR <= 0xFFFFu, "TIM1 16 bit");
_Static_assert(PWM_DTG <= 0xFFu, "DTG 8 bit");

static void write_ccmr_ccer(uint32_t ccmr1, uint32_t ccmr2, uint32_t ccer)
{
    TIM1->CCMR1 = ccmr1;
    TIM1->CCMR2 = ccmr2;
    TIM1->CCER = ccer;
}

void pwm_stage(pwm_phase_t a, pwm_phase_t b, pwm_phase_t c)
{
    const pwm_phase_t m[3] = { a, b, c };
    uint32_t ccmr1 = TIM1->CCMR1, ccmr2 = TIM1->CCMR2, ccer = TIM1->CCER;
    for (uint32_t i = 0; i < 3u; i++) {
        const uint32_t ocm = (m[i] == PWM_PH_PWM) ? 6u : 4u;
        if (i == 0u) ccmr1 = (ccmr1 & ~TIM_CCMR1_OC1M) | (ocm << TIM_CCMR1_OC1M_Pos);
        if (i == 1u) ccmr1 = (ccmr1 & ~TIM_CCMR1_OC2M) | (ocm << TIM_CCMR1_OC2M_Pos);
        if (i == 2u) ccmr2 = (ccmr2 & ~TIM_CCMR2_OC3M) | (ocm << TIM_CCMR2_OC3M_Pos);
        const uint32_t e = 1u << (4u * i), ne = 1u << (4u * i + 2u);
        ccer |= e;
        if (m[i] == PWM_PH_FLOAT) ccer &= ~ne; else ccer |= ne;
    }
    write_ccmr_ccer(ccmr1, ccmr2, ccer);
}

void pwm_set_duty(uint32_t permille)
{
    if (permille > DUTY_MAX_PERMILLE) permille = DUTY_MAX_PERMILLE;
    const uint32_t ccr = DUTY_TO_CCR(permille);
    TIM1->CCR1 = ccr;
    TIM1->CCR2 = ccr;
    TIM1->CCR3 = ccr;
}

void pwm_init(void)
{
    LL_APB2_GRP1_EnableClock(LL_APB2_GRP1_PERIPH_TIM1);
    LL_APB2_GRP1_ForceReset(LL_APB2_GRP1_PERIPH_TIM1);
    LL_APB2_GRP1_ReleaseReset(LL_APB2_GRP1_PERIPH_TIM1);
    LL_DBGMCU_APB2_GRP1_FreezePeriph(LL_DBGMCU_APB2_GRP1_TIM1_STOP);
    g_pwm_killed = false;
    s_off = false; s_trig = PWM_TRIG_ON;

    TIM1->BDTR = TIM_BDTR_OSSI | TIM_BDTR_OSSR | (PWM_DTG << TIM_BDTR_DTG_Pos) | TIM_BDTR_LOCK_1;
    TIM1->CR2 = TIM_CR2_CCPC;

    TIM1->PSC = 0;
    TIM1->ARR = PWM_ARR;
    TIM1->RCR = 0;
    TIM1->CR1 = TIM_CR1_ARPE | TIM_CR1_CMS_0;

    uint32_t ccmr1 = (4u << TIM_CCMR1_OC1M_Pos) | TIM_CCMR1_OC1PE | (4u << TIM_CCMR1_OC2M_Pos) | TIM_CCMR1_OC2PE;
    uint32_t ccmr2 = (4u << TIM_CCMR2_OC3M_Pos) | TIM_CCMR2_OC3PE | (6u << TIM_CCMR2_OC4M_Pos) | TIM_CCMR2_OC4PE;

    uint32_t ccer = TIM_CCER_CC1E | TIM_CCER_CC1NE | TIM_CCER_CC2E | TIM_CCER_CC2NE |
                    TIM_CCER_CC3E | TIM_CCER_CC3NE | TIM_CCER_CC4E;
    write_ccmr_ccer(ccmr1, ccmr2, ccer);
    pwm_set_duty(0);
    TIM1->CCR4 = PWM_CCR4_ADC_TRIG;

    TIM1->EGR = TIM_EGR_UG;
    pwm_commit();
    TIM1->SR = 0;

    TIM1->CR1 |= TIM_CR1_CEN;
}

bool pwm_outputs_on(void)
{
    const uint32_t primask = irq_lock();
    bool on = false;
    if (!g_pwm_killed) {
        TIM1->BDTR |= TIM_BDTR_MOE;

        if (g_pwm_killed) TIM1->BDTR &= ~TIM_BDTR_MOE;
        on = !g_pwm_killed;
    }
    irq_unlock(primask);
    return on;
}

bool pwm_idle(void)
{
    pwm_stage(PWM_PH_FLOAT, PWM_PH_FLOAT, PWM_PH_FLOAT);
    pwm_commit();
    pwm_set_duty(0);
    return pwm_outputs_on();
}

void pwm_sense_off(bool on) { s_off = on; }

// CCR4 is preloaded: it takes effect at the next counter turn, before the next trigger. The trigger is the down-count
// match, so an off-time sample ends while counting down; anything else means the write came too late.
pwm_trig_t pwm_trig_next(void)
{
    const pwm_trig_t now = s_trig;
    if (!s_off) { s_trig = PWM_TRIG_ON; s_vbus_n = 0u; }
    else if (++s_vbus_n >= SENSE_VBUS_EVERY) { s_trig = PWM_TRIG_VBUS; s_vbus_n = 0u; }
    else s_trig = PWM_TRIG_OFF;
    TIM1->CCR4 = s_trig == PWM_TRIG_OFF ? PWM_CCR4_OFF_TRIG : s_trig == PWM_TRIG_VBUS ? PWM_CCR4_VBUS_TRIG : PWM_CCR4_ADC_TRIG;
    if (now != PWM_TRIG_ON && (now == PWM_TRIG_OFF) != ((TIM1->CR1 & TIM_CR1_DIR) != 0u)) return PWM_TRIG_BAD;
    return now;
}

void pwm_kill_clear(void)
{
    g_pwm_killed = false;
}
