#ifndef SCOPE_H
#define SCOPE_H

#include <stdint.h>
#include "measure.h"

#define SCOPE_N         1024u
#define SCOPE_MAGIC     0x53434F50u
#define SCOPE_STEP_NONE 7u

enum { SCOPE_TRIG_NOW = 0, SCOPE_TRIG_STEP0 = 1 };

typedef struct {
    uint16_t bemf[3], neutral, shunt[3];
    uint16_t ccr_step;
} scope_sample_t;

typedef struct {
    uint32_t magic, n, rate_hz;
    volatile uint32_t arm, decim, trig;
    volatile uint32_t done, count, seq;
} scope_ctl_t;

extern volatile scope_ctl_t g_scope;
extern scope_sample_t g_scope_buf[SCOPE_N];

void scope_init(void);
#ifdef MOTOR_SIM
void scope_sim_set(uint32_t hz, uint32_t duty, uint32_t ma, uint32_t vbus_mv);
#endif
void scope_isr(const meas_sample_t *s, uint32_t step, uint32_t ccr);

#endif
