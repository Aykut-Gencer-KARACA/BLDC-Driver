#ifndef MOTOR_SM_H
#define MOTOR_SM_H

#include <stdbool.h>
#include <stdint.h>
#include "measure.h"

#define MSM_SPIN_WAIT_MS    300u
#define MSM_REV_STILL_MS    400u   /* reverse start only after the rotor has been still this long */
#define MSM_SPIN_RETRIES    10u
#define MSM_ADC_STALE_MS    3u

typedef enum {
    MSM_WAIT_ARM = 0,
    MSM_IDLE,
    MSM_STARTING,
    MSM_SPIN_WAIT,
    MSM_RUN,
    MSM_FAULT,
} msm_state_t;

void msm_init(void);

void msm_beep_power_on(void);

void msm_on_sample(const meas_sample_t *s);
void msm_on_timer(uint32_t now_us);
msm_state_t msm_poll(uint32_t now_us, const meas_sample_t *s);

msm_state_t msm_state(void);
uint32_t msm_rpm(void);
uint32_t msm_starts(void);

#endif
