#ifndef MEASURE_H
#define MEASURE_H

#include <stdbool.h>
#include <stdint.h>
#include "board_config.h"
#include "phase.h"

typedef struct {
    uint16_t bemf[PHASE_COUNT];
    uint16_t neutral;
    uint16_t neutral_ph;
    uint16_t pot;
    uint16_t shunt[PHASE_COUNT];
    uint16_t trig;   // pwm_trig_t: where in the PWM period it was taken
    uint32_t seq;
    uint32_t t_us;
} meas_sample_t;

void measure_update(void);

const meas_sample_t *measure_latest(void);

bool measure_copy(meas_sample_t *out);

static inline uint32_t meas_current_ma(uint32_t raw) { return raw * I_MA_PER_LSB_NUM / I_MA_PER_LSB_DEN; }
static inline uint32_t meas_phase_mv(uint32_t raw)   { return raw * VPH_MV_PER_LSB_NUM / VPH_MV_PER_LSB_DEN; }
static inline uint32_t meas_neutral_mv(uint32_t raw) { return raw * VN_MV_PER_LSB_NUM / VN_MV_PER_LSB_DEN; }
static inline uint32_t meas_neutral_to_phase(uint32_t raw)
{
    const uint32_t v = (raw * NEUTRAL_CORR_NUM + NEUTRAL_CORR_DEN / 2u) / NEUTRAL_CORR_DEN;
    return v > ADC_FULL_SCALE ? ADC_FULL_SCALE : v;
}

static inline uint32_t meas_spin_mv(const meas_sample_t *s)
{
    uint32_t mx = 0u;
    for (int p = 0; p < PHASE_COUNT; p++) {
        const uint32_t v = s->bemf[p], n = s->neutral_ph;
        const uint32_t d = meas_phase_mv(v > n ? v - n : n - v);
        if (d > mx) mx = d;
    }
    return mx;
}

#define MEAS_VBUS_MIN_CCR   400u
static inline bool meas_vbus_valid(uint32_t ccr) { return ccr >= MEAS_VBUS_MIN_CCR; }
static inline uint32_t meas_vbus_raw(const meas_sample_t *s, phase_t pwm_phase) { return s->bemf[pwm_phase]; }

#endif
