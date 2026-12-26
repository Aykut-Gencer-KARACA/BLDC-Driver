#include "comm_timing.h"
#include "irq_lock.h"
#include "bemf_zc.h"
#include "commutation.h"
#include "motor_cfg.h"
#include "stm32f4xx.h"

// Back-EMF at the end of each on-time step, summed over one electrical turn: divider and inductance errors cancel (each phase floats
// once rising and once falling), only a turning rotor leaves a sum. A single step cannot tell them apart below about 1100 rpm.
#define TURN_SUM_COUNTS   60
#define TURN_START_COUNTS 60    // assumed for each step before the first full turn
#define CRAWL_CLOSE_STEPS 5u    // a step this many times the closing one: no motor turns that slowly here, a held rotor whose noise passes for crossings does

_Static_assert(ADV_MAX_DEG <= 25u && TIMING_ADVANCE_DEG <= ADV_MAX_DEG, "avans 30 dereceye (ZC'nin kendisi) yaklasmamali");
_Static_assert(STEP_US_MIN * (30u - ADV_MAX_DEG) / 60u >= ZC_LAG_COMP_US, "en hizda bekleme negatif olmasin");
_Static_assert(STEP_US_MAX < 0x7FFFFFFFu / 4u, "tasma");
_Static_assert(ZC_TIMEOUT_PERCENT >= 100u && ZC_TIMEOUT_PERCENT <= 300u, "zc bekleme penceresi");
_Static_assert(COMM_STEPS == 6u, "bir elektriksel tur");
_Static_assert(ZC_COAST_MAX < ZC_MISS_MAX, "tahminle gecilen adimlar kilitli rotoru gizlememeli");
_Static_assert(ZC_MISS_SLOWDOWN_PERCENT >= 100u && STEP_US_MAX * ZC_TIMEOUT_PERCENT < 0xFFFFFFFFu && STEP_US_MAX * ZC_MISS_SLOWDOWN_PERCENT < 0xFFFFFFFFu, "tasma");

static volatile uint32_t s_T;
static volatile uint32_t s_miss;
// one struct: one base address, so ct_sample stays short
static struct {
    uint32_t t_comm, last_zc;
    uint32_t weak;        // steps in a row without proof of rotation
    int32_t past;         // last sample of the step: counts past the reference
    int32_t turn[6];      // the same for the last six on-time steps
    int32_t sum;
    uint32_t turn_i;
    uint32_t good;        // crossings in a row: the period is proven
    int32_t skew;         // off-time sensing: the 0 V threshold reads rising crossings this late and falling ones this early, in us
    bool last_zc_ok, scheduled;
    bool proof;           // previous step proved rotation: a neutral offset can fake every other step, never two in a row
} c;

static uint32_t clamp(uint32_t v, uint32_t lo, uint32_t hi) { return v < lo ? lo : (v > hi ? hi : v); }

_Static_assert(ADV_LOW_DEG <= TIMING_ADVANCE_DEG && ADV_HIGH_STEP_US < ADV_LOW_STEP_US, "avans egrisi");

static uint32_t adv_x10(uint32_t T)
{
    const uint32_t lo = g_mcfg.adv_low, hi = g_mcfg.adv_high;
    if (T >= ADV_LOW_STEP_US) return lo * 10u;
    if (T <= ADV_HIGH_STEP_US) return hi * 10u;
    return lo * 10u + (hi - lo) * 10u * (ADV_LOW_STEP_US - T) / (ADV_LOW_STEP_US - ADV_HIGH_STEP_US);
}

static uint32_t wait_us(uint32_t T) { return T * (300u - adv_x10(T)) / 600u; }

void ct_start(uint32_t t_comm_us, uint32_t step_us)
{
    s_T = clamp(step_us, STEP_US_MIN, STEP_US_MAX);
    s_miss = 0u;
    for (uint32_t k = 0; k < COMM_STEPS; k++) c.turn[k] = TURN_START_COUNTS;
    c.sum = TURN_START_COUNTS * (int32_t)COMM_STEPS; c.turn_i = 0u; c.past = TURN_START_COUNTS;
    c.proof = true; c.weak = 0u; c.good = 0u; c.skew = 0;
    c.last_zc_ok = false;
    ct_commutated(t_comm_us);
}

void ct_commutated(uint32_t t_us)
{
    const uint32_t pm = irq_lock();
    c.t_comm = t_us;
    c.scheduled = false;
    const bool off = zc_off(), proof = zc_swung() || (off && c.past >= (int32_t)ZC_OFF_MIN_COUNTS);
    if (!off) {
        c.sum += c.past - c.turn[c.turn_i];
        c.turn[c.turn_i] = c.past;
        c.turn_i = (c.turn_i + 1u) % COMM_STEPS;
    }
    c.weak = (proof && c.proof) || (!off && c.sum >= TURN_SUM_COUNTS) ? 0u : c.weak + 1u;
    c.proof = proof;
    zc_begin_step(comm_step(comm_current()), t_us, zc_blank_us(s_T));
    if (wait_us(s_T) < 1000000u / PWM_FREQ_HZ + ZC_LAG_COMP_US) zc_fast_confirm();
    irq_unlock(pm);
}

ct_event_t ct_sample(const meas_sample_t *s, uint32_t *at_us)
{
    if (zc_usable(s)) c.past = zc_past(s);
    if (c.weak >= ZC_WEAK_MAX || s_T >= CRAWL_CLOSE_STEPS * g_msteps.ramp_close_us) return CT_STALL;
    if (c.scheduled) return CT_NONE;
    uint32_t zc;
    if (zc_process(s, &zc)) {
        const bool off = zc_off(), rising = off && comm_step(comm_current())->rising;
        if (off) zc += (uint32_t)(rising ? -c.skew : c.skew);
        if (c.last_zc_ok) {
            if (off) {   // a wrong skew makes every other interval long and the next one short
                const int32_t e = (int32_t)(zc - c.last_zc - s_T) / 8, max = (int32_t)(s_T / 8u);
                c.skew += rising ? e : -e;
                c.skew = c.skew < 0 ? 0 : c.skew > max ? max : c.skew;
            }
            const uint32_t i = clamp(zc - c.last_zc, s_T / 2u, 2u * s_T);
            s_T = clamp((s_T + i + 1u) / 2u, STEP_US_MIN, STEP_US_MAX);
            if (c.good < ZC_COAST_GOOD) c.good++;
        }
        if (!zc_crossed()) c.good = 0u;   // crossing hidden by the blanking: good enough to follow the rotor, not to predict from
        c.last_zc = zc;
        c.last_zc_ok = true;
        s_miss = 0u;
        c.scheduled = true;

        const uint32_t wait = wait_us(s_T);
        uint32_t at = zc + (wait > ZC_LAG_COMP_US ? wait - ZC_LAG_COMP_US : 0u);
        if ((int32_t)(at - s->t_us) < 2) at = s->t_us + 2u;
        *at_us = at;
        return CT_SCHEDULE;
    }
    // Crossing overdue at a proven speed: the rotor cannot stop within a step, so commutate when the prediction says.
    if (!zc_pending() && c.good >= ZC_COAST_GOOD && s_miss < ZC_COAST_MAX && s->t_us - c.last_zc >= s_T + wait_us(s_T)) {
        c.scheduled = true;
        s_miss++;
        c.last_zc += s_T;
        *at_us = s->t_us;
        return CT_SCHEDULE;
    }
    if ((uint32_t)(s->t_us - c.t_comm) >= s_T * ZC_TIMEOUT_PERCENT / 100u) {
        c.scheduled = true;
        c.last_zc_ok = false;
        c.good = 0u;
        s_T = clamp(s_T * ZC_MISS_SLOWDOWN_PERCENT / 100u, STEP_US_MIN, STEP_US_MAX);
        if (++s_miss >= ZC_MISS_MAX) return CT_STALL;
        *at_us = s->t_us;
        return CT_SCHEDULE;
    }
    return CT_NONE;
}

uint32_t ct_step_us(void) { return s_T; }
uint32_t ct_advance_deg(void) { return (adv_x10(s_T) + 5u) / 10u; }
uint32_t ct_misses(void) { return s_miss; }
uint32_t ct_erpm(void) { const uint32_t t = s_T; return t ? 60000000u / (6u * t) : 0u; }
uint32_t ct_rpm(void) { return ct_erpm() / g_mcfg.pole_pairs; }
