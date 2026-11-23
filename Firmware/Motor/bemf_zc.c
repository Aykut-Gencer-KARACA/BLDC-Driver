#include "bemf_zc.h"

#define PWM_PERIOD_US_CEIL  ((1000000u + PWM_FREQ_HZ - 1u) / PWM_FREQ_HZ)

_Static_assert(ZC_CONFIRM_SAMPLES >= 1u && ZC_CONFIRM_SAMPLES <= 8u, "onay ornek sayisi");
_Static_assert(BLANKING_PERCENT < 50u, "blanking ZC'yi (adimin ortasi) ortmemeli");

static const comm_step_t *s_step;
static uint32_t s_t0, s_blank;
static uint32_t s_cnt, s_first_us;
static bool s_found;
static zc_ref_t s_ref = (zc_ref_t)ZC_METHOD;
static volatile uint32_t s_rail;
static bool s_demag_seen;
static volatile uint32_t s_demag_steps;

uint32_t zc_blank_us(uint32_t step_period_us)
{
    const uint32_t pct = step_period_us * BLANKING_PERCENT / 100u;
    const uint32_t min = BLANKING_MIN_PWM * PWM_PERIOD_US_CEIL;
    return pct > min ? pct : min;
}

void zc_begin_step(const comm_step_t *step, uint32_t t_start_us, uint32_t blank_us)
{
    s_step = step;
    s_t0 = t_start_us;
    s_blank = blank_us;
    s_cnt = 0u;
    s_found = false;
    s_demag_seen = false;
}

void zc_set_rail(uint32_t counts) { s_rail = counts; }
uint32_t zc_demag_steps(void) { return s_demag_steps; }

bool zc_process(const meas_sample_t *s, uint32_t *zc_us)
{
    if (s_step == 0 || s_found) return false;
    if ((uint32_t)(s->t_us - s_t0) < s_blank) { s_cnt = 0u; return false; }

    const uint32_t v = s->bemf[s_step->flt];
    const uint32_t ref = (s_ref == ZC_REF_HALF_BUS) ? (uint32_t)s->bemf[s_step->pwm] / 2u : s->neutral_ph;
    const bool after = s_step->rising ? (v > ref) : (v < ref);

    const uint32_t rail = s_rail;
    if (rail && after) {
        const uint32_t m = rail / DEMAG_RAIL_DIV;
        if (s_step->rising ? (v + m >= rail) : (v <= m)) {
            if (!s_demag_seen) { s_demag_seen = true; s_demag_steps++; }
            s_cnt = 0u;
            return false;
        }
    }

    if (!after) { s_cnt = 0u; return false; }
    if (s_cnt == 0u) s_first_us = s->t_us;
    if (++s_cnt < ZC_CONFIRM_SAMPLES) return false;

    s_found = true;
    *zc_us = s_first_us;
    return true;
}

void zc_set_ref(zc_ref_t r) { s_ref = r; }
