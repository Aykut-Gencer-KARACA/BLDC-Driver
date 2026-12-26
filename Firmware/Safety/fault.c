#include "fault.h"
#include "irq_lock.h"
#include "clock.h"
#include "protect_current.h"
#include "protect_voltage.h"
#include "pwm.h"
#include "timebase.h"
#include "stm32f4xx.h"

static volatile fault_code_t s_active;
static volatile uint16_t s_count[FAULT_COUNT];
static fault_code_t s_last;
static fault_boot_t s_boot;
static bool s_parked;
static volatile bool s_retrig;
static uint32_t s_age, s_zero;

static bool permanent(fault_code_t c) { return c == FAULT_CLOCK_CSS || c == FAULT_CLOCK_INIT || c == FAULT_WDG_INIT; }

void fault_init(void)
{
    s_active = FAULT_NONE; s_last = FAULT_NONE;
    for (uint32_t k = 0; k < FAULT_COUNT; k++) s_count[k] = 0u;
    s_parked = false; s_age = 0u; s_zero = 0u; s_retrig = false;
}

void fault_set_boot(fault_boot_t b) { s_boot = b; }
fault_boot_t fault_boot(void) { return s_boot; }

void fault_raise(fault_code_t c)
{
    pwm_kill();
    if (c == FAULT_NONE || c >= FAULT_COUNT) c = FAULT_KILL_UNKNOWN;
    const uint32_t pm = irq_lock();
    if (s_count[c] < 0xFFFFu) s_count[c]++;
    if (s_active == FAULT_NONE || (permanent(c) && !permanent(s_active))) s_active = c;
    else s_retrig = true;   // cause still present: restart the hold time
    irq_unlock(pm);
}

static void park(void)
{
    const uint32_t pm = irq_lock();
    tb_cancel();
    pwm_kill_clear();
    s_parked = pwm_idle();
    irq_unlock(pm);
}

fault_ev_t fault_poll(bool thr_zero)
{
    if (clock_css_failed() && !permanent(s_active)) {
        fault_raise(FAULT_CLOCK_CSS);
        s_parked = false;
    }
    if (pwm_is_killed() && s_active == FAULT_NONE) fault_raise(FAULT_KILL_UNKNOWN);
    if (s_active == FAULT_NONE) return FAULT_EV_NONE;

    s_last = s_active;
    if (permanent(s_active)) {
        pwm_kill();
        return FAULT_EV_NONE;
    }

    if (!s_parked || pwm_is_killed()) {
        park();
        s_age++;
        return s_parked ? FAULT_EV_PARKED : FAULT_EV_NONE;
    }

    if (s_retrig) { s_retrig = false; s_age = 0u; s_zero = 0u; }
    if (s_age < FAULT_HOLD_MS) s_age++;
    s_zero = thr_zero ? (s_zero < FAULT_ZERO_MS ? s_zero + 1u : s_zero) : 0u;
    if (s_age >= FAULT_HOLD_MS && s_zero >= FAULT_ZERO_MS) {
        bool cleared = false;
        const uint32_t pm = irq_lock();
        if (!pwm_is_killed() && !s_retrig) { s_active = FAULT_NONE; cleared = true; }
        irq_unlock(pm);
        if (!cleared) return FAULT_EV_NONE;
        pc_clear();   // re-arm the AWD only after the old fault is gone
        pv_init();
        s_parked = false; s_age = 0u; s_zero = 0u;
        return FAULT_EV_CLEARED;
    }
    return FAULT_EV_NONE;
}

bool fault_active(void) { return s_active != FAULT_NONE; }
fault_code_t fault_code(void) { return s_active; }
fault_code_t fault_last(void) { return s_last; }
uint32_t fault_count(fault_code_t c) { return c < FAULT_COUNT ? s_count[c] : 0u; }
bool fault_parked(void) { return s_parked; }
