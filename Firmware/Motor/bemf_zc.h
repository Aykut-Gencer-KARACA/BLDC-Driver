#ifndef BEMF_ZC_H
#define BEMF_ZC_H

#include <stdbool.h>
#include <stdint.h>
#include "board_config.h"
#include "commutation.h"
#include "measure.h"

typedef enum {
    ZC_REF_NEUTRAL = ZC_METHOD_NEUTRAL,
    ZC_REF_HALF_BUS = ZC_METHOD_HALF_BUS,
} zc_ref_t;

uint32_t zc_blank_us(uint32_t step_period_us);

void zc_begin_step(const comm_step_t *step, uint32_t t_start_us, uint32_t blank_us);

bool zc_process(const meas_sample_t *s, uint32_t *zc_us);

void zc_set_rail(uint32_t counts);
uint32_t zc_demag_steps(void);

void zc_set_ref(zc_ref_t r);

#endif
