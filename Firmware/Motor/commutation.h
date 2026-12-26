#ifndef COMMUTATION_H
#define COMMUTATION_H

#include <stdbool.h>
#include <stdint.h>
#include "phase.h"

#define COMM_STEPS 6u

typedef struct {
    phase_t pwm;
    phase_t low;
    phase_t flt;
    bool    rising;
} comm_step_t;

const comm_step_t *comm_step(uint32_t idx);

void comm_start(uint32_t idx);

uint32_t comm_advance(void);

uint32_t comm_current(void);

void comm_stop(void);

void comm_set_reverse(bool rev);

bool comm_reversed(void);

#endif
