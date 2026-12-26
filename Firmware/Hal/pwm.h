#ifndef PWM_H
#define PWM_H

#include <stdbool.h>
#include <stdint.h>
#include "stm32f4xx.h"
#include "board_config.h"

typedef enum {
    PWM_PH_PWM = 0,
    PWM_PH_LOW,
    PWM_PH_FLOAT,
} pwm_phase_t;

void pwm_init(void);

void pwm_stage(pwm_phase_t a, pwm_phase_t b, pwm_phase_t c);

static inline void pwm_commit(void) { TIM1->EGR = TIM_EGR_COMG; }

void pwm_set_duty(uint32_t permille);

bool pwm_idle(void);

bool pwm_outputs_on(void);

extern volatile bool g_pwm_killed;
static inline void pwm_kill(void)
{
    TIM1->BDTR &= ~TIM_BDTR_MOE;
    g_pwm_killed = true;
}
static inline bool pwm_is_killed(void) { return g_pwm_killed; }
static inline bool pwm_outputs_enabled(void) { return (TIM1->BDTR & TIM_BDTR_MOE) != 0u; }

void pwm_kill_clear(void);

typedef enum { PWM_TRIG_ON = 0, PWM_TRIG_OFF, PWM_TRIG_VBUS, PWM_TRIG_BAD } pwm_trig_t;   // where in the PWM period a sample was taken
void pwm_sense_off(bool on);
pwm_trig_t pwm_trig_next(void);   // once per injected group, first thing in the ISR: places the next sample, returns where this one was taken

#endif
