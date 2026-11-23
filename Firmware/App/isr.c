#include "adc.h"
#include "clock.h"
#include "fault.h"
#include "measure.h"
#include "motor_sm.h"
#include "commutation.h"
#include "protect_current.h"
#include "pwm.h"
#include "scope.h"
#include "timebase.h"

void ADC_IRQHandler(void)
{
    if (adc_awd_take() && pc_awd_hit(clock_cycles())) fault_raise(FAULT_OVERCURRENT);
    if (!adc_jeoc_take()) return;
    measure_update();
    const meas_sample_t *s = measure_latest();
    msm_on_sample(s);
    const msm_state_t st = msm_state();
    const bool driving = (st == MSM_RUN || st == MSM_STARTING) && pwm_outputs_enabled();
    scope_isr(s, driving ? comm_current() : SCOPE_STEP_NONE, TIM1->CCR1);
}

void TIM2_IRQHandler(void)
{
    if (tb_take()) msm_on_timer(tb_now());
}
