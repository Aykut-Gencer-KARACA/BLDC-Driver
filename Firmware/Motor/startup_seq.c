#include "startup_seq.h"
#include "irq_lock.h"
#include "bemf_zc.h"
#include "comm_timing.h"
#include "commutation.h"
#include "measure.h"
#include "motor_cfg.h"
#include "pwm.h"
#include "timebase.h"
#include "stm32f4xx.h"

_Static_assert(RAMP_STEP_END_US < RAMP_STEP_START_US && RAMP_STEP_END_US >= STEP_US_MIN, "rampa araligi");
_Static_assert(RAMP_DECAY_PERMILLE > 500u && RAMP_DECAY_PERMILLE < 1000u, "rampa carpani");
_Static_assert(ALIGN_DUTY_PERMILLE <= DUTY_MAX_PERMILLE && RAMP_DUTY_PERMILLE <= DUTY_MAX_PERMILLE, "duty");
_Static_assert(ALIGN_RAMP_PERCENT > 0u && ALIGN_RAMP_PERCENT < 50u && (ALIGN_MS * ALIGN_RAMP_PERCENT) % 100u == 0u, "hizalama rampasi");
_Static_assert(RAMP_SOFT_STEPS > 0u && ALIGN_DUTY_PERMILLE <= RAMP_DUTY_PERMILLE, "yumusak rampa");
_Static_assert(RAMP_CLOSE_STEP_US >= RAMP_STEP_END_US && RAMP_CLOSE_STEP_US < RAMP_STEP_START_US, "kapali cevrim esigi");
_Static_assert(ZC_GOOD_TO_CLOSE_LOOP >= 2u && ZC_GOOD_TO_CLOSE_LOOP < RAMP_HOLD_STEPS, "devir sayisi");

static volatile st_state_t s_st = ST_IDLE;
static volatile uint32_t s_t_state;
static uint32_t s_spin_max_mv;
static uint32_t s_i_sum, s_i_n;
static volatile uint32_t s_attempts, s_steps, s_hold, s_good;
static uint32_t s_spin_waits;
static volatile uint32_t s_T;
static volatile bool s_zc_this_step;
static uint32_t s_handover_duty = RAMP_DUTY_PERMILLE;
static uint32_t s_vbus_hint_mv;

static volatile uint32_t s_catches;
static uint32_t c_k, c_cand, c_cnt, c_t_cand, c_t_last, c_T, c_good, c_line_sum, c_line_n, c_line;
#define C_NONE 0xFFu
#define SPIN_WAITS_MAX   10u
#define RAMP_TIMEOUT_US  3000000u

static void enter(st_state_t st, uint32_t now) { s_st = st; s_t_state = now; }

static void outputs_float(void)
{
    pwm_set_duty(0u);
    comm_stop();
}

void st_start(uint32_t now_us)
{
    tb_cancel();
    outputs_float();
    s_attempts = 0u;
    s_spin_waits = 0u;
    s_spin_max_mv = 0u;
    s_handover_duty = g_mcfg.ramp_duty;
    enter(ST_SPIN_CHECK, now_us);
}

void st_abort(void)
{
    const uint32_t pm = irq_lock();
    s_st = ST_IDLE;
    irq_unlock(pm);
    tb_cancel();
    outputs_float();
}

static uint32_t step_of(uint32_t hi, uint32_t lo)
{
    for (uint32_t k = 0; k < COMM_STEPS; k++) {
        const comm_step_t *st = comm_step(k);
        if (st->pwm == hi && st->low == lo) return k;
    }
    return C_NONE;
}

static void spin_retry_or_fail(uint32_t now)
{
    if (s_attempts > 0u && ++s_spin_waits <= SPIN_WAITS_MAX) enter(ST_RETRY_PAUSE, now);
    else enter(ST_FAIL_SPINNING, now);
}

static void catch_begin(uint32_t now)
{
    const uint32_t pm = irq_lock();
    c_k = C_NONE; c_cand = C_NONE; c_cnt = 0u; c_T = 0u; c_good = 0u; c_t_last = 0u;
    c_line_sum = 0u; c_line_n = 0u; c_line = 0u;
    enter(ST_CATCH, now);
    irq_unlock(pm);
}

static void catch_sample(const meas_sample_t *s)
{
    uint32_t hi = 0u, lo = 0u;
    for (uint32_t p = 1u; p < PHASE_COUNT; p++) {
        if (s->bemf[p] > s->bemf[hi]) hi = p;
        if (s->bemf[p] < s->bemf[lo]) lo = p;
    }
    const uint32_t mid = PHASE_COUNT * (PHASE_COUNT - 1u) / 2u - hi - lo;
    if (hi == lo || s->bemf[hi] < s->bemf[mid] + CATCH_MARGIN_COUNTS ||
        s->bemf[mid] < s->bemf[lo] + CATCH_MARGIN_COUNTS) return;
    const uint32_t k = step_of(hi, lo);
    if (k == C_NONE) return;
    if (k == c_k) { c_cnt = 0u; c_line_sum += s->bemf[hi] - s->bemf[lo]; c_line_n++; return; }
    if (k != c_cand) { c_cand = k; c_cnt = 0u; c_t_cand = s->t_us; }
    if (++c_cnt < 2u) return;

    if (c_k != C_NONE && k == (c_k + 1u) % COMM_STEPS) {
        const uint32_t i = c_t_cand - c_t_last;
        if (c_T == 0u) { c_T = i; c_good = 1u; }
        else if (i >= c_T / 2u && i <= 2u * c_T) { c_T = (c_T + i) / 2u; c_good++; }
        else { c_T = 0u; c_good = 0u; }
    } else { c_T = 0u; c_good = 0u; }
    c_line = c_line_n ? c_line_sum / c_line_n : 0u;
    c_line_sum = 0u; c_line_n = 0u;
    c_k = k; c_t_last = c_t_cand; c_cand = C_NONE; c_cnt = 0u;

    if (c_good >= CATCH_GOOD_STEPS && c_T >= STEP_US_MIN && c_T <= CATCH_STEP_US_MAX) {
        const uint32_t vb = s_vbus_hint_mv ? s_vbus_hint_mv : CATCH_VBUS_DEFAULT_MV;
        uint32_t d = meas_phase_mv(c_line) * DUTY_SCALE / vb;
        if (d < DUTY_MIN_PERMILLE) d = DUTY_MIN_PERMILLE;
        if (d > DUTY_MAX_PERMILLE) d = DUTY_MAX_PERMILLE;
        s_handover_duty = d;
        pwm_set_duty(d);
        comm_start(k);
        ct_start(c_t_last, c_T);
        s_catches++;
        s_st = ST_DONE;
    }
}

static uint32_t ramp_duty(uint32_t steps)
{
    if (steps >= RAMP_SOFT_STEPS) return g_mcfg.ramp_duty;
    const uint32_t x = steps * 1000u / RAMP_SOFT_STEPS;
    const uint32_t sm = x * x / 1000u * (3000u - 2u * x) / 1000u;
    return g_mcfg.align_duty + (g_mcfg.ramp_duty - g_mcfg.align_duty) * sm / 1000u;
}

static void ramp_begin(uint32_t now)
{
    s_attempts++;
    s_steps = 0u; s_hold = 0u; s_good = 0u;
    s_T = g_mcfg.ramp_start_us;
    pwm_set_duty(ramp_duty(0u));
    comm_start(1u);
    s_zc_this_step = false;
    zc_begin_step(comm_step(1u), now, zc_blank_us(s_T));
    enter(ST_RAMP, now);
    tb_schedule_at(now + s_T);
}

st_state_t st_poll(uint32_t now, const meas_sample_t *s)
{
    const st_state_t st = s_st;                 // state first: st_timer() may change both in between
    const int32_t dt = (int32_t)(now - s_t_state);
    const uint32_t el = dt > 0 ? (uint32_t)dt : 0u;   // st_timer() can stamp a time later than now
    switch (st) {
    case ST_SPIN_CHECK: {
        if (s) {
            const uint32_t d = meas_spin_mv(s);
            if (d > s_spin_max_mv) s_spin_max_mv = d;
        }
        if (s_spin_max_mv > MOTOR_SPIN_BEMF_MV) {
            outputs_float();
#if CATCH_SPIN_ENABLE
            catch_begin(now);
#else
            spin_retry_or_fail(now);
#endif
            break;
        }
        if (el >= SPIN_CHECK_MS * 1000u) {
            pwm_set_duty(0u);
            pwm_stage(PWM_PH_LOW, PWM_PH_LOW, PWM_PH_LOW);
            pwm_commit();
            enter(ST_PRECHARGE, now);
        }
        break;
    }
    case ST_PRECHARGE:
        if (el >= PRECHARGE_MS * 1000u) {
            pwm_set_duty(0u);
            comm_start(COMM_STEPS - 1u);   // pre-align 60 deg behind step 0: no dead point if the rotor rests opposite step 0
            s_i_sum = 0u; s_i_n = 0u;
            enter(ST_ALIGN, now);
        }
        break;
    case ST_ALIGN: {
        const uint32_t e = el >= ALIGN_MS * 500u ? el - ALIGN_MS * 500u : el;   // each half ramps from 0 again
        const uint32_t x = e >= ALIGN_MS * ALIGN_RAMP_PERCENT * 10u ? 1000u : e / (ALIGN_MS * ALIGN_RAMP_PERCENT / 100u);
        const uint32_t sm = x * x / 1000u * (3000u - 2u * x) / 1000u;
        pwm_set_duty(g_mcfg.align_duty * sm / 1000u);
        if (el >= ALIGN_MS * 500u && comm_current() != 0u) comm_start(0u);
        if (s) {
            s_i_sum += s->shunt[comm_step(comm_current())->low]; s_i_n++;
            if (s_i_n >= I_CONT_AVG_MS) {
                if (s_i_sum / s_i_n > I_CONT_LIMIT_COUNTS) { outputs_float(); enter(ST_FAIL_OVERCURRENT, now); break; }
                s_i_sum = 0u; s_i_n = 0u;
            }
        }
        if (el >= ALIGN_MS * 1000u) ramp_begin(now);
        break;
    }
    case ST_RAMP:
        if (el >= RAMP_TIMEOUT_US) { tb_cancel(); outputs_float(); enter(ST_FAIL_NO_ZC, now); }
        break;
    case ST_CATCH:
        if (el >= CATCH_MS * 1000u) {
            const uint32_t pm = irq_lock();
            if (s_st == ST_CATCH) spin_retry_or_fail(now);
            irq_unlock(pm);
        }
        break;
    case ST_RETRY_PAUSE:
        if (el >= RETRY_PAUSE_MS * 1000u) { s_spin_max_mv = 0u; enter(ST_SPIN_CHECK, now); }
        break;
    default:
        break;
    }
    return s_st;
}

bool st_timer(uint32_t now, uint32_t *next_us)
{
    if (s_st != ST_RAMP) return false;
    const uint32_t pm = irq_lock();
    bool sched = false;
    if (s_zc_this_step && s_T <= g_msteps.ramp_close_us) s_good++; else s_good = 0u;
    (void)comm_advance();
    s_steps++;
    if (s_good >= ZC_GOOD_TO_CLOSE_LOOP) {
        ct_start(now, s_T);
        s_st = ST_DONE;
    } else if (s_T <= g_msteps.ramp_end_us && ++s_hold > RAMP_HOLD_STEPS) {
        outputs_float();
        s_t_state = now;
        s_st = (s_attempts >= STARTUP_MAX_RETRIES) ? ST_FAIL_NO_ZC : ST_RETRY_PAUSE;
    } else {
        pwm_set_duty(ramp_duty(s_steps));
        s_T = s_T * g_mcfg.ramp_decay / 1000u;
        if (s_T < g_msteps.ramp_end_us) s_T = g_msteps.ramp_end_us;
        s_zc_this_step = false;
        zc_begin_step(comm_step(comm_current()), now, zc_blank_us(s_T));
        *next_us = now + s_T;
        sched = true;
    }
    irq_unlock(pm);
    return sched;
}

void st_sample(const meas_sample_t *s)
{
    if (s_st == ST_CATCH) { catch_sample(s); return; }
    if (s_st != ST_RAMP) return;
    s_zc_this_step = zc_bemf_after(s);   // the last sample before the commutation decides
}

st_state_t st_state(void) { return s_st; }
uint32_t st_attempts(void) { return s_attempts; }
uint32_t st_ramp_steps(void) { return s_steps; }
uint32_t st_step_us(void) { return s_T; }
uint32_t st_handover_duty(void) { return s_handover_duty; }
uint32_t st_catches(void) { return s_catches; }
void st_set_vbus_hint(uint32_t mv) { s_vbus_hint_mv = mv; }
