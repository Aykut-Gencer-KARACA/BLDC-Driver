#ifndef COMM_TIMING_H
#define COMM_TIMING_H

#include <stdbool.h>
#include <stdint.h>
#include "measure.h"

typedef enum {
    CT_NONE = 0,
    CT_SCHEDULE,
    CT_STALL,
} ct_event_t;

void ct_start(uint32_t t_comm_us, uint32_t step_us);

void ct_commutated(uint32_t t_us);

ct_event_t ct_sample(const meas_sample_t *s, uint32_t *at_us);

uint32_t ct_step_us(void);
uint32_t ct_advance_deg(void);
uint32_t ct_misses(void);
uint32_t ct_erpm(void);
uint32_t ct_rpm(void);

#endif
