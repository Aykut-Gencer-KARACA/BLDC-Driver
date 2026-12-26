#include "motor_cfg.h"
#include <stddef.h>
#include <string.h>

#define TUNED_KV_PP   (MOTOR_KV * MOTOR_POLE_PAIRS)
#define RAMP_MAX_US   2700000u   /* below the 3 s ramp timeout */

mcfg_t g_mcfg = { MOTOR_POLE_PAIRS, MOTOR_KV, DUTY_MIN_PERMILLE, ALIGN_DUTY_PERMILLE, RAMP_DUTY_PERMILLE, RAMP_STEP_START_US, RAMP_DECAY_PERMILLE, ADV_LOW_DEG, TIMING_ADVANCE_DEG };
mcfg_steps_t g_msteps = { RAMP_STEP_END_US, RAMP_CLOSE_STEP_US, SENSE_OFF_STEP_US };

static uint32_t clamp(uint32_t v, uint32_t lo, uint32_t hi) { return v < lo ? lo : (v > hi ? hi : v); }
static bool in(uint32_t v, uint32_t lo, uint32_t hi) { return v >= lo && v <= hi; }

static mcfg_steps_t steps_of(const mcfg_t *c)
{
    const uint32_t k = c->kv * c->pole_pairs;
    mcfg_steps_t s;
    s.ramp_end_us = clamp(RAMP_STEP_END_US * TUNED_KV_PP / k, 200u, 2000u);
    s.ramp_close_us = s.ramp_end_us * RAMP_CLOSE_STEP_US / RAMP_STEP_END_US;
    s.sense_off_us = clamp(SENSE_OFF_STEP_US * TUNED_KV_PP / k, 200u, 2000u);
    return s;
}

bool mcfg_valid(const mcfg_t *c)
{
    if (!in(c->pole_pairs, 1u, 20u) || !in(c->kv, 100u, 5000u) || !in(c->duty_min, DUTY_MIN_OFF_PERMILLE, 250u) ||
        !in(c->align_duty, 30u, 200u) || !in(c->ramp_duty, 130u, 300u) || c->align_duty > c->ramp_duty ||
        !in(c->ramp_start_us, 5000u, STEP_US_MAX) || !in(c->ramp_decay, 980u, 998u) ||
        !in(c->adv_high, 5u, ADV_MAX_DEG) || c->adv_low > c->adv_high) return false;
    const uint32_t end = steps_of(c).ramp_end_us;
    return (c->ramp_start_us - end) * 1000u / (1000u - c->ramp_decay) + RAMP_HOLD_STEPS * end <= RAMP_MAX_US;
}

static uint32_t crc32(const uint8_t *p, uint32_t n)
{
    uint32_t c = 0xFFFFFFFFu;
    while (n--) {
        c ^= *p++;
        for (uint32_t k = 0; k < 8u; k++) c = (c & 1u) ? (c >> 1) ^ 0xEDB88320u : c >> 1;
    }
    return ~c;
}

mcfg_status_t mcfg_load(const mcfg_store_t *f)
{
    if (f->magic == 0xFFFFFFFFu) return MCFG_DEFAULT;    // erased sector
    const uint32_t n = f->magic == MCFG_MAGIC ? sizeof(mcfg_t) : f->magic == MCFG_MAGIC_V1 ? offsetof(mcfg_t, adv_low) : 0u;
    if (n == 0u) return MCFG_REJECTED;
    mcfg_t v = g_mcfg;   // the defaults stay where the record is shorter
    uint32_t crc;
    memcpy(&v, &f->v, n);
    memcpy(&crc, (const uint8_t *)&f->v + n, sizeof crc);
    if (crc != crc32((const uint8_t *)&v, n) || !mcfg_valid(&v)) return MCFG_REJECTED;
    g_mcfg = v;
    g_msteps = steps_of(&g_mcfg);
    return MCFG_STORED;
}
