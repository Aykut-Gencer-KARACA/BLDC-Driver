#include "beep.h"
#include "irq_lock.h"
#include "board_config.h"
#include "commutation.h"
#include "pwm.h"
#include "stm32f4xx.h"

typedef struct { uint8_t half; uint8_t ms10; } note_t;

static const note_t T_POWER[] = { {15, 12}, {0, 4}, {12, 12}, {0, 4}, {10, 18}, {0, 0} };
static const note_t T_ARMED[] = { {8, 8}, {0, 6}, {8, 8}, {0, 0} };
static const note_t *const TUNES[BEEP_TUNE_COUNT] = { T_POWER, T_ARMED };

static const note_t *s_tune;
static uint32_t s_idx, s_ms, s_pre;
static volatile uint32_t s_half, s_cnt, s_side, s_toggles;

static void silence(void)
{
    s_half = 0u;
    pwm_set_duty(0u);
    pwm_stage(PWM_PH_FLOAT, PWM_PH_FLOAT, PWM_PH_FLOAT);
    pwm_commit();
}

void beep_init(void) { s_tune = 0; s_half = 0u; s_toggles = 0u; }

void beep_stop(void)
{
    const uint32_t pm = irq_lock();
    s_tune = 0;
    silence();
    irq_unlock(pm);
}

void beep_play(beep_tune_t t)
{
#if BEEP_ENABLE
    if (t >= BEEP_TUNE_COUNT) return;
    beep_stop();
    s_tune = TUNES[t]; s_idx = 0u; s_ms = 0u; s_pre = PRECHARGE_MS;
    pwm_set_duty(0u);
    pwm_stage(PWM_PH_LOW, PWM_PH_LOW, PWM_PH_LOW);
    pwm_commit();
#else
    (void)t;
#endif
}

bool beep_active(void) { return s_tune != 0; }

void beep_poll(void)
{
    if (!s_tune) return;
    if (s_pre) { if (--s_pre == 0u) silence(); return; }
    const note_t *n = &s_tune[s_idx];
    if (s_ms == 0u) {
        if (n->ms10 == 0u) { beep_stop(); return; }
        const uint32_t pm = irq_lock();
        if (n->half) {
            pwm_set_duty(BEEP_DUTY_PERMILLE);
            s_side = 0u; s_cnt = 0u;
            comm_start(0u);
            s_half = n->half;
        } else silence();
        irq_unlock(pm);
    }
    if (++s_ms >= n->ms10 * 10u) { s_ms = 0u; s_idx++; }
}

void beep_isr(void)
{
    const uint32_t h = s_half;
    if (!h) return;
    if (++s_cnt < (s_side ? (h + 1u) / 2u : h + h / 2u)) return;
    s_cnt = 0u;
    s_side ^= 1u;

    if (s_side) pwm_stage(PWM_PH_LOW, PWM_PH_PWM, PWM_PH_FLOAT);
    else        pwm_stage(PWM_PH_PWM, PWM_PH_LOW, PWM_PH_FLOAT);
    pwm_commit();
    s_toggles++;
}

uint32_t beep_toggles(void) { return s_toggles; }
