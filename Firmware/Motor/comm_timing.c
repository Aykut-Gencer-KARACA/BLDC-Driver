#include "comm_timing.h"
#include "irq_lock.h"
#include "bemf_zc.h"
#include "commutation.h"
#include "stm32f4xx.h"

_Static_assert(TIMING_ADVANCE_DEG <= 25u, "avans 30 dereceye (ZC'nin kendisi) yaklasmamali");
_Static_assert(STEP_US_MIN * (30u - TIMING_ADVANCE_DEG) / 60u >= ZC_LAG_COMP_US, "en hizda bekleme negatif olmasin");
_Static_assert(STEP_US_MAX < 0x7FFFFFFFu / 4u, "tasma");

static volatile uint32_t s_T;
static uint32_t s_t_comm;
static uint32_t s_last_zc;
static bool s_last_zc_ok;
static bool s_scheduled;
static volatile uint32_t s_miss;

static uint32_t clamp(uint32_t v, uint32_t lo, uint32_t hi) { return v < lo ? lo : (v > hi ? hi : v); }

void ct_start(uint32_t t_comm_us, uint32_t step_us)
{
    s_T = clamp(step_us, STEP_US_MIN, STEP_US_MAX);
    s_miss = 0u;
    s_last_zc_ok = false;
    ct_commutated(t_comm_us);
}

void ct_commutated(uint32_t t_us)
{
    const uint32_t pm = irq_lock();
    s_t_comm = t_us;
    s_scheduled = false;
    zc_begin_step(comm_step(comm_current()), t_us, zc_blank_us(s_T));
    irq_unlock(pm);
}

ct_event_t ct_sample(const meas_sample_t *s, uint32_t *at_us)
{
    if (s_scheduled) return CT_NONE;
    uint32_t zc;
    if (zc_process(s, &zc)) {
        if (s_last_zc_ok) {
            const uint32_t i = clamp(zc - s_last_zc, s_T / 2u, 2u * s_T);
            s_T = clamp((s_T + i + 1u) / 2u, STEP_US_MIN, STEP_US_MAX);
        }
        s_last_zc = zc;
        s_last_zc_ok = true;
        s_miss = 0u;
        s_scheduled = true;

        const uint32_t wait = s_T * (30u - TIMING_ADVANCE_DEG) / 60u;
        uint32_t at = zc + (wait > ZC_LAG_COMP_US ? wait - ZC_LAG_COMP_US : 0u);
        if ((int32_t)(at - s->t_us) < 2) at = s->t_us + 2u;
        *at_us = at;
        return CT_SCHEDULE;
    }
    if ((uint32_t)(s->t_us - s_t_comm) >= s_T) {
        s_scheduled = true;
        s_last_zc_ok = false;
        if (++s_miss >= ZC_MISS_MAX) return CT_STALL;
        *at_us = s->t_us;
        return CT_SCHEDULE;
    }
    return CT_NONE;
}

uint32_t ct_step_us(void) { return s_T; }
uint32_t ct_misses(void) { return s_miss; }
uint32_t ct_erpm(void) { return 60000000u / (6u * s_T); }
uint32_t ct_rpm(void) { return ct_erpm() / MOTOR_POLE_PAIRS; }
