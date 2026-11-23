#ifndef STARTUP_SEQ_H
#define STARTUP_SEQ_H

#include <stdbool.h>
#include <stdint.h>
#include "measure.h"

typedef enum {
    ST_IDLE = 0,
    ST_SPIN_CHECK,
    ST_PRECHARGE,
    ST_ALIGN,
    ST_RAMP,
    ST_RETRY_PAUSE,
    ST_CATCH,
    ST_DONE,
    ST_FAIL_SPINNING,
    ST_FAIL_OVERCURRENT,
    ST_FAIL_NO_ZC,
} st_state_t;

void st_start(uint32_t now_us);

void st_abort(void);

st_state_t st_poll(uint32_t now_us, const meas_sample_t *s);
bool st_timer(uint32_t now_us, uint32_t *next_us);
void st_sample(const meas_sample_t *s);

st_state_t st_state(void);
uint32_t st_attempts(void);
uint32_t st_ramp_steps(void);
uint32_t st_step_us(void);
uint32_t st_handover_duty(void);
uint32_t st_catches(void);
void st_set_vbus_hint(uint32_t mv);

#endif
