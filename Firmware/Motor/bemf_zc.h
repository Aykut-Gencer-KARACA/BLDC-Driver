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
void zc_fast_confirm(void);
bool zc_crossed(void);   // the side before the reference was seen: false if the crossing was already over when blanking ended
bool zc_pending(void);   // first sample past the reference seen, not confirmed yet
bool zc_swung(void);     // crossing found after back-EMF clearly on the other side: proves rotation too
int32_t zc_past(const meas_sample_t *s);          // counts past the reference, negative before it
bool zc_bemf_after(const meas_sample_t *s);   // back-EMF clearly past the reference: proves rotation, unlike a crossing found in noise

void zc_set_ref(zc_ref_t r);
void zc_set_off(bool off);   // off-time samples from the next zc_begin_step on
bool zc_off(void);
bool zc_usable(const meas_sample_t *s);   // sampled at the point this step expects

#endif
