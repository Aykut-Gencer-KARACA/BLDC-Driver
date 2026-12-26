#include "duty_ctrl.h"
#include "board_config.h"
#include "pwm.h"

_Static_assert(DUTY_RAMP_UP_PER_MS > 0u && DUTY_RAMP_DOWN_PER_MS > 0u, "rampa hizlari");
_Static_assert(DUTY_RAMP_DOWN_REGEN_PER_MS > 0u && DUTY_RAMP_DOWN_REGEN_PER_MS <= DUTY_RAMP_DOWN_PER_MS, "rejen rampasi");
_Static_assert(DUTY_MIN_PERMILLE > 0u, "calisirken duty 0 olamaz (fren)");

static bool s_run;
static uint32_t s_duty, s_target, s_min = DUTY_MIN_PERMILLE;
static uint32_t s_cap[DC_CAP_COUNT];
static bool s_hold, s_slow;
static uint32_t s_low_ms;

static uint32_t cap_min(void)
{
    uint32_t c = DUTY_MAX_PERMILLE;
    for (uint32_t i = 0; i < DC_CAP_COUNT; i++) if (s_cap[i] < c) c = s_cap[i];
    return c < s_min ? s_min : c;
}

void dc_init(void)
{
    s_run = false; s_duty = 0u; s_target = 0u; s_min = DUTY_MIN_PERMILLE; s_hold = false; s_slow = false;
    for (uint32_t i = 0; i < DC_CAP_COUNT; i++) s_cap[i] = 1000u;
}

void dc_run(uint32_t start)
{
    if (start < s_min) start = s_min;
    const uint32_t c = cap_min();
    s_duty = start > c ? c : start;
    s_run = true;
    pwm_set_duty(s_duty);
}

void dc_set_min(uint32_t p) { s_min = p; }
void dc_stop(void) { s_run = false; s_duty = 0u; }

void dc_set_target(uint32_t p) { s_target = p > DUTY_MAX_PERMILLE ? DUTY_MAX_PERMILLE : p; }
void dc_set_cap(dc_cap_src_t src, uint32_t m) { if (src < DC_CAP_COUNT) s_cap[src] = m; }
void dc_hold_decrease(bool hold) { s_hold = hold; }
void dc_slow_decrease(bool slow) { s_slow = slow; }

uint32_t dc_step(void)
{
    if (!s_run) return 0u;
    uint32_t tgt = s_target < s_min ? s_min : s_target;
    const uint32_t cap = cap_min();
    if (tgt > cap) tgt = cap;

    if (s_duty > cap) {
        s_duty = cap;
    } else if (tgt > s_duty) {
        s_duty = (tgt - s_duty > DUTY_RAMP_UP_PER_MS) ? s_duty + DUTY_RAMP_UP_PER_MS : tgt;
    } else if (tgt < s_duty && !s_hold) {
        const uint32_t r = s_slow ? DUTY_RAMP_DOWN_REGEN_PER_MS : DUTY_RAMP_DOWN_PER_MS;
        const uint32_t stop = tgt < DUTY_MIN_PERMILLE && s_duty > DUTY_MIN_PERMILLE ? DUTY_MIN_PERMILLE : tgt;
        if (s_duty > DUTY_MIN_PERMILLE) { s_duty = (s_duty - stop > r) ? s_duty - r : stop; s_low_ms = 0u; }
        else if (++s_low_ms >= DUTY_RAMP_DOWN_LOW_MS) { s_duty--; s_low_ms = 0u; }
    }
    pwm_set_duty(s_duty);
    return s_duty;
}

uint32_t dc_duty(void) { return s_duty; }
bool dc_running(void) { return s_run; }
bool dc_stop_ready(void) { return s_run && s_target == 0u && s_duty <= s_min; }
