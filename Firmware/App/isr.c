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
#ifdef MOTOR_SIM
#include "motor_plant.h"
#endif

void ADC_IRQHandler(void)
{
#ifdef MOTOR_SIM
    (void)adc_awd_take();   // the shunt pins are open here, the current limit is checked on the model below
#else
    if (adc_awd_take() && pc_awd_hit(clock_cycles())) fault_raise(FAULT_OVERCURRENT);
#endif
    if (!adc_jeoc_take()) return;
    measure_update();
    const meas_sample_t *s = measure_latest();
#ifdef MOTOR_SIM
    plant_advance(tb_now());
    plant_sample((meas_sample_t *)s);   // pot stays real
    if (s->shunt[comm_step(comm_current())->low] > I_TRIP_COUNTS && pc_awd_hit(clock_cycles())) fault_raise(FAULT_OVERCURRENT);
#endif
    msm_on_sample(s);
    const msm_state_t st = msm_state();
    const bool driving = (st == MSM_RUN || st == MSM_STARTING) && pwm_outputs_enabled();
    static meas_sample_t shown;
    if (s->trig != PWM_TRIG_VBUS) shown = *s;   // off-time sensing: the lone on-time sample would show up as a spike
    scope_isr(&shown, driving ? comm_current() : SCOPE_STEP_NONE, TIM1->CCR1);
}

void TIM2_IRQHandler(void)
{
#ifdef MOTOR_SIM
    if (!tb_take()) return;
    plant_advance(tb_now());
    msm_on_timer(tb_now());
    plant_advance(tb_now());
#else
    if (tb_take()) msm_on_timer(tb_now());
#endif
}
