#include "protect_current.h"
#include "irq_lock.h"
#include "adc.h"
#include "board_config.h"
#include "measure.h"
#include "pwm.h"
#include "stm32f4xx.h"

#define HYST_COUNTS  (I_CONT_LIMIT_COUNTS * 9u / 10u)

_Static_assert(I_CONT_LIMIT_COUNTS < I_TRIP_COUNTS, "yavas sinir hizli esigin altinda olmali");
_Static_assert(I_CONT_AVG_MS >= 1u && I_CONT_AVG_MS <= 50u, "ortalama penceresi");

static volatile bool s_trip;
static volatile uint32_t s_sum, s_n;
static uint32_t s_ms[I_CONT_AVG_MS];
static uint32_t s_i, s_avg, s_cap = 1000u, s_over_at_min;
static uint32_t s_hit_at;
static bool s_hit_seen;

void pc_init(void)
{
    s_trip = false;
    s_sum = 0u; s_n = 0u;
    for (uint32_t k = 0; k < I_CONT_AVG_MS; k++) s_ms[k] = 0u;
    s_i = 0u; s_avg = 0u; s_cap = 1000u; s_over_at_min = 0u;
    s_hit_at = 0u; s_hit_seen = false;
}

void pc_awd_isr(void)
{
    pwm_kill();
    adc_awd_disarm();
    s_trip = true;
}

bool pc_awd_hit(uint32_t now_cyc)
{
    const bool confirmed = s_hit_seen && (now_cyc - s_hit_at) <= I_TRIP_CONFIRM_CYC;
    s_hit_seen = true;
    s_hit_at = now_cyc;
    if (confirmed) pc_awd_isr();
    return confirmed;
}

bool pc_tripped(void) { return s_trip; }

void pc_sample(uint32_t raw) { s_sum += raw; s_n++; }

pc_status_t pc_poll(uint32_t duty_now)
{
    uint32_t sum, n;
    const uint32_t pm = irq_lock();
    sum = s_sum; n = s_n; s_sum = 0u; s_n = 0u;
    irq_unlock(pm);

    s_ms[s_i] = n ? sum / n : 0u;
    s_i = (s_i + 1u) % I_CONT_AVG_MS;
    uint32_t acc = 0u;
    for (uint32_t k = 0; k < I_CONT_AVG_MS; k++) acc += s_ms[k];
    s_avg = acc / I_CONT_AVG_MS;

    if (s_avg > I_CONT_LIMIT_COUNTS) {
        const uint32_t base = (s_cap < duty_now) ? s_cap : duty_now;
        s_cap = (base > DUTY_MIN_PERMILLE + PC_CAP_STEP) ? base - PC_CAP_STEP : DUTY_MIN_PERMILLE;
        if (s_cap <= DUTY_MIN_PERMILLE) {
            if (++s_over_at_min >= PC_STOP_MS) return PC_STOP;
        }
        return PC_LIMITING;
    }
    s_over_at_min = 0u;
    if (s_avg < HYST_COUNTS && s_cap < 1000u) {
        s_cap = (s_cap + PC_CAP_RISE < 1000u) ? s_cap + PC_CAP_RISE : 1000u;
    }
    return s_cap < 1000u ? PC_LIMITING : PC_OK;
}

uint32_t pc_cap(void) { return s_cap; }
uint32_t pc_avg_ma(void) { return meas_current_ma(s_avg); }

void pc_clear(void)
{
    pc_init();
    adc_awd_arm();
}
