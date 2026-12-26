#include "motor_sm.h"
#include "irq_lock.h"
#include "beep.h"
#include "bemf_zc.h"
#include "comm_timing.h"
#include "commutation.h"
#include "duty_ctrl.h"
#include "fault.h"
#include "motor_cfg.h"
#include "protect_current.h"
#include "protect_temp.h"
#include "protect_voltage.h"
#include "pwm.h"
#include "startup_seq.h"
#include "command.h"
#include "speed_ctrl.h"
#include "timebase.h"
#include "stm32f4xx.h"
#ifdef MOTOR_SIM
#include "motor_sim.h"
#endif

static volatile msm_state_t s_state = MSM_WAIT_ARM;
static uint32_t s_t_state, s_spin_tries, s_starts, s_moving_us;
static uint32_t s_seq, s_seq_same;

static bool s_beep_ok, s_beep_armed;

static void enter(msm_state_t st, uint32_t now) { s_state = st; s_t_state = now; }

static inline bool closed_loop(msm_state_t st)
{
    return st == MSM_RUN || (st == MSM_STARTING && st_state() == ST_DONE);
}

static void sense_on(void) { zc_set_off(false); pwm_sense_off(false); }

// Below DUTY_MIN_PERMILLE the on pulse is too short to read the back-EMF in it: that range opens only once the steps are really sensed in the off time.
static void sense_poll(uint32_t target, uint32_t duty)
{
    const bool was = zc_off(), slow = ct_step_us() > g_msteps.sense_off_us;
    const bool off = was ? duty <= SENSE_OFF_LEAVE_PERMILLE && (slow || duty < DUTY_MIN_PERMILLE)
                         : slow && target != 0u && g_mcfg.duty_min < DUTY_MIN_PERMILLE && duty < SENSE_OFF_LEAVE_PERMILLE;
    zc_set_off(off);
    dc_set_min((was && slow) || g_mcfg.duty_min > DUTY_MIN_PERMILLE ? g_mcfg.duty_min : DUTY_MIN_PERMILLE);
}

static void halt(msm_state_t next, uint32_t now)
{
    const uint32_t pm = irq_lock();
    s_state = next; s_t_state = now;
    tb_cancel();
    beep_stop();
    zc_set_rail(0u);
    sense_on();
    st_abort();
    dc_stop();
    irq_unlock(pm);
}

static void enter_fault(uint32_t now)
{
    halt(MSM_FAULT, now);
    cmd_disarm();
}

static void trip(fault_code_t code, uint32_t now)
{
    fault_raise(code);
    enter_fault(now);
}

void msm_init(void)
{
    cmd_init(); dc_init(); pc_init(); pv_init(); fault_init(); tmp_init(); beep_init();
    tb_cancel();
    comm_stop();
    sense_on();
    st_abort();
    (void)pwm_idle();
    s_spin_tries = 0u; s_starts = 0u; s_beep_ok = false; s_beep_armed = false;
    enter(MSM_WAIT_ARM, 0u);
}

void msm_beep_power_on(void)
{
    s_beep_ok = true;
    if (s_state == MSM_WAIT_ARM) beep_play(BEEP_POWER_ON);
}

void msm_on_sample(const meas_sample_t *s)
{
    if (fault_active()) return;
    const msm_state_t st = s_state;
    if (st == MSM_WAIT_ARM || st == MSM_IDLE) { beep_isr(); return; }
    if (!closed_loop(st)) { if (st == MSM_STARTING) st_sample(s); return; }

    const comm_step_t *cs = comm_step(comm_current());
    pc_sample(s->shunt[cs->low]);
    if (s->trig == PWM_TRIG_VBUS || (s->trig == PWM_TRIG_ON && meas_vbus_valid(TIM1->CCR1))) pv_sample(meas_vbus_raw(s, cs->pwm));

    uint32_t at;
    const ct_event_t ev = ct_sample(s, &at);
    if (ev == CT_SCHEDULE) tb_schedule_at(at);
    else if (ev == CT_STALL) fault_raise(FAULT_STALL);
}

void msm_on_timer(uint32_t now)
{
    if (fault_active()) return;
    const msm_state_t st = s_state;
    if (closed_loop(st)) {
        (void)comm_advance();
        ct_commutated(now);
        pwm_sense_off(zc_off());
    } else if (st == MSM_STARTING) {
        uint32_t next;
        if (st_timer(now, &next)) tb_schedule_at(next);
    }
}

static fault_code_t st_fail_code(st_state_t st)
{
    switch (st) {
    case ST_FAIL_OVERCURRENT: return FAULT_STARTUP_OVERCURRENT;
    case ST_FAIL_NO_ZC:       return FAULT_STARTUP_NO_ZC;
    case ST_FAIL_SPINNING:    return FAULT_STARTUP_SPINNING;
    default:                  return FAULT_NONE;
    }
}

static void begin_start(uint32_t now)
{
    beep_stop(); s_beep_armed = false;
    comm_set_reverse(cmd_reverse());
    zc_set_rail(0u);
    if (pv_mv()) st_set_vbus_hint(pv_mv());
    pc_init(); pv_init(); dc_init();
    enter(MSM_STARTING, now);
    st_start(now);
}

msm_state_t msm_poll(uint32_t now, const meas_sample_t *s)
{
    int32_t pot = s ? (int32_t)s->pot : -1;
#if POT_INVERTED
    if (pot >= 0) pot = (int32_t)ADC_FULL_SCALE - (pot > (int32_t)ADC_FULL_SCALE ? (int32_t)ADC_FULL_SCALE : pot);
#endif
#ifdef MOTOR_SIM
    pot = sim_pot_raw(pot);
#endif
    cmd_update(pot);
    const tmp_status_t tst = tmp_poll();
    if (tst == TMP_STOP && !fault_active()) fault_raise(tmp_dead() ? FAULT_TEMP_SENSOR : FAULT_OVERTEMP);
    const bool stop = cmd_stop_requested();
    if (stop && !fault_active()) fault_raise(FAULT_USER_STOP);

    if (fault_active() && s_state != MSM_FAULT) enter_fault(now);
    const fault_ev_t fev = fault_poll(cmd_is_zero() && tmp_start_ok() && !stop);
    if (fault_active() && s_state != MSM_FAULT) enter_fault(now);

    const uint32_t seq = s ? s->seq : s_seq;
    s_seq_same = (seq == s_seq) ? s_seq_same + 1u : 0u;
    s_seq = seq;
    if ((s_state == MSM_STARTING || s_state == MSM_RUN) && s_seq_same >= MSM_ADC_STALE_MS) {
        trip(FAULT_ADC_STALL, now);
    }

    const uint32_t el_ms = (now - s_t_state) / 1000u;
    if (s_state != MSM_IDLE || (s && meas_spin_mv(s) > MOTOR_SPIN_BEMF_MV)) s_moving_us = now;
    const bool still = now - s_moving_us >= MSM_REV_STILL_MS * 1000u;
    const bool want = cmd_want() && (s_state == MSM_IDLE || cmd_reverse() == comm_reversed());

    switch (s_state) {
    case MSM_WAIT_ARM:
        beep_poll();
        if (cmd_armed()) { enter(MSM_IDLE, now); s_beep_armed = s_beep_ok; }
        break;
    case MSM_IDLE:
        beep_poll();
        if (s_beep_armed && !beep_active() && s && meas_spin_mv(s) <= MOTOR_SPIN_BEMF_MV) { s_beep_armed = false; beep_play(BEEP_ARMED); }
        if (want && tst == TMP_OK && (cmd_reverse() == comm_reversed() || still)) {
            s_spin_tries = 0u; begin_start(now);
        }
        break;
    case MSM_STARTING: {
        if (!want) { halt(MSM_IDLE, now); break; }
        const st_state_t st = st_poll(now, s);
        if (st == ST_DONE) {
            const uint32_t pm = irq_lock();
            dc_run(st_handover_duty());
            spd_reset(st_handover_duty());
            enter(MSM_RUN, now);
            irq_unlock(pm);
            s_starts++;
        } else if (st == ST_FAIL_SPINNING && s_spin_tries < MSM_SPIN_RETRIES) {
            s_spin_tries++;
            halt(MSM_SPIN_WAIT, now);
        } else if (st >= ST_FAIL_SPINNING) {
            trip(st_fail_code(st), now);
        }
        break;
    }
    case MSM_SPIN_WAIT:
        if (!want) enter(MSM_IDLE, now);
        else if (el_ms >= MSM_SPIN_WAIT_MS) begin_start(now);
        break;
    case MSM_RUN: {
        const uint32_t d = dc_duty();
        const pc_status_t pcs = pc_poll(d);
        const pv_status_t pvs = pv_poll(d);
        if (pcs == PC_STOP) { trip(FAULT_OVERCURRENT_AVG, now); break; }
        if (pvs == PV_STOP_UV) { trip(FAULT_UNDERVOLTAGE, now); break; }
        if (pvs == PV_STOP_OV) { trip(FAULT_OVERVOLTAGE, now); break; }
        dc_set_cap(DC_CAP_CURRENT, pc_cap());
        dc_set_cap(DC_CAP_VOLTAGE, pv_cap());
        dc_hold_decrease(pv_hold());
        dc_slow_decrease(pv_regen());
        dc_set_cap(DC_CAP_TEMP, tmp_cap());
        zc_set_rail(pv_valid() ? VBUS_MV_TO_COUNTS(pv_mv()) : 0u);
        uint32_t tgt = 0u;
        if (want) {
            const uint32_t r = cmd_rpm_target();
            tgt = r ? spd_step(r, ct_rpm(), d) : cmd_duty_permille();
            if (!r) spd_reset(d);
        }
        sense_poll(tgt, d);
        dc_set_target(tgt);
        (void)dc_step();
        if (dc_stop_ready()) halt(MSM_IDLE, now);
        break;
    }
    case MSM_FAULT:
        if (fev == FAULT_EV_CLEARED) enter(MSM_WAIT_ARM, now);
        break;
    default:
        halt(MSM_IDLE, now);
        break;
    }
    return s_state;
}

msm_state_t msm_state(void) { return s_state; }
uint32_t msm_rpm(void) { return s_state == MSM_RUN ? ct_rpm() : 0u; }
uint32_t msm_starts(void) { return s_starts; }
