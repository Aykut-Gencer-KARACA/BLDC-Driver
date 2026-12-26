#include "bemf_zc.h"
#include "pwm.h"

#define PWM_PERIOD_US_CEIL  ((1000000u + PWM_FREQ_HZ - 1u) / PWM_FREQ_HZ)

_Static_assert(ZC_CONFIRM_SAMPLES >= 1u && ZC_CONFIRM_SAMPLES <= 8u, "onay ornek sayisi");
_Static_assert(BLANKING_PERCENT < 50u, "blanking ZC'yi (adimin ortasi) ortmemeli");

// one struct: one base address, so zc_process stays short
static struct {
    const comm_step_t *step;
    uint32_t t0, blank, mid;
    uint32_t cnt, first_us, need;
    uint32_t prev_t, prev_d;
    uint32_t trig;       // the only samples this step may use
    zc_ref_t ref;
    bool found, prev_ok, demag_seen;
    bool before;         // a sample on the "before" side seen since blanking ended
    bool far;            // that side was far from the reference
    bool off;            // this step is sensed in the PWM off time: driven phases at 0 V, floating phase = 1.5 x back-EMF
} z = { .need = ZC_CONFIRM_SAMPLES, .trig = PWM_TRIG_ON, .ref = (zc_ref_t)ZC_METHOD };
static volatile bool s_off_next;
static volatile uint32_t s_rail, s_demag_steps;

uint32_t zc_blank_us(uint32_t step_period_us)
{
    const uint32_t pct = step_period_us * BLANKING_PERCENT / 100u;
    const uint32_t min = BLANKING_MIN_PWM * PWM_PERIOD_US_CEIL;
    return pct > min ? pct : min;
}

void zc_begin_step(const comm_step_t *step, uint32_t t_start_us, uint32_t blank_us)
{
    z.step = step;
    z.mid = 2u * blank_us;
    z.off = s_off_next;
    z.trig = z.off ? PWM_TRIG_OFF : PWM_TRIG_ON;
    z.t0 = t_start_us;
    z.blank = z.off && blank_us > ZC_OFF_BLANK_US ? ZC_OFF_BLANK_US : blank_us;
    z.cnt = 0u;
    z.found = false;
    z.demag_seen = false;
    z.prev_ok = false;
    z.before = false;
    z.far = false;
    z.need = ZC_CONFIRM_SAMPLES;
}

void zc_fast_confirm(void) { z.need = 1u; }
bool zc_crossed(void) { return z.before; }
bool zc_pending(void) { return z.cnt > 0u && !z.found; }
bool zc_swung(void) { return z.found && z.far; }

void zc_set_rail(uint32_t counts) { s_rail = counts; }
uint32_t zc_demag_steps(void) { return s_demag_steps; }

void zc_set_off(bool off) { s_off_next = off; }
bool zc_off(void) { return z.off; }
bool zc_usable(const meas_sample_t *s) { return s->trig == z.trig; }

static uint32_t ref_of(const meas_sample_t *s) { return z.off ? ZC_OFF_REF_COUNTS : (z.ref == ZC_REF_HALF_BUS) ? (uint32_t)s->bemf[z.step->pwm] / 2u : s->neutral_ph; }

int32_t zc_past(const meas_sample_t *s)
{
    if (z.step == 0) return 0;
    const int32_t d = (int32_t)s->bemf[z.step->flt] - (int32_t)ref_of(s);
    return z.step->rising ? d : -d;
}

bool zc_bemf_after(const meas_sample_t *s) { return zc_past(s) >= (int32_t)(z.off ? ZC_OFF_MIN_COUNTS : ZC_MIN_BEMF_COUNTS); }

bool zc_process(const meas_sample_t *s, uint32_t *zc_us)
{
    if (z.step == 0 || z.found || !zc_usable(s)) return false;
    if ((uint32_t)(s->t_us - z.t0) < z.blank) { z.cnt = 0u; z.prev_ok = false; z.before = false; return false; }

    const uint32_t v = s->bemf[z.step->flt];
    const uint32_t ref = ref_of(s);
    const bool after = z.step->rising ? (v > ref) : (v < ref);

    if (after) {
        bool demag;
        if (z.off) {   // a released phase freewheels at the rail, or at 0 V where it looks like a falling crossing
            const uint32_t rail = s_rail, bus = rail ? rail : VBUS_MV_TO_COUNTS(CATCH_VBUS_DEFAULT_MV);
            demag = z.step->rising ? v >= bus / 2u : (!z.before && s->t_us - z.t0 < z.mid);
        } else {
            uint32_t rail = s_rail;
            if (!rail) rail = s->bemf[z.step->pwm];   // bus not read yet or stale: the driven phase shows it in the same sample
            const uint32_t m = rail / DEMAG_RAIL_DIV;
            demag = rail && (z.step->rising ? (v + m >= rail) : (v <= m));
        }
        if (demag) {
            if (!z.demag_seen) { z.demag_seen = true; s_demag_steps++; }
            z.cnt = 0u;
            z.prev_ok = false;
            return false;
        }
    }

    if (!after) {
        z.cnt = 0u;
        z.before = true;
        z.prev_ok = true;
        z.prev_t = s->t_us;
        z.prev_d = z.step->rising ? ref - v : v - ref;
        if (z.prev_d >= (z.off ? ZC_OFF_MIN_COUNTS : ZC_BEFORE_BEMF_COUNTS)) z.far = true;
        return false;
    }
    if (z.cnt == 0u) {
        const uint32_t d1 = z.step->rising ? v - ref : ref - v;
        const uint32_t gap = s->t_us - z.prev_t;
        if (z.prev_ok && gap <= 2u * PWM_PERIOD_US_CEIL && z.prev_d + d1 > 0u)
            z.first_us = z.prev_t + gap * z.prev_d / (z.prev_d + d1);
        else
            z.first_us = s->t_us;
    }
    if (++z.cnt < z.need) return false;

    z.found = true;
    *zc_us = z.first_us;
    return true;
}

void zc_set_ref(zc_ref_t r) { z.ref = r; }
