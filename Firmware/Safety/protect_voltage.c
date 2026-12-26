#include "protect_voltage.h"
#include "irq_lock.h"
#include "board_config.h"
#include "measure.h"
#include "stm32f4xx.h"

#define C_LOW        VBUS_LOW_COUNTS
#define C_LOW_REL    VBUS_MV_TO_COUNTS(VBUS_LOW_REL_MV)
#define C_CUT        VBUS_MV_TO_COUNTS(VBUS_CUTOFF_MV)
#define C_HIGH       VBUS_HIGH_COUNTS
#define C_HIGH_REL   VBUS_MV_TO_COUNTS(VBUS_HIGH_REL_MV)
#define C_OV         VBUS_MV_TO_COUNTS(VBUS_OV_STOP_MV)
#define C_RG_RISE    VBUS_MV_TO_COUNTS(VBUS_REGEN_RISE_MV)
#define C_RG_REL     VBUS_MV_TO_COUNTS(VBUS_REGEN_REL_MV)

_Static_assert(C_CUT < C_LOW && C_LOW < C_LOW_REL && C_LOW_REL < C_HIGH_REL, "dusuk esik sirasi");
_Static_assert(C_HIGH_REL < C_HIGH && C_HIGH < C_OV && C_OV <= ADC_FULL_SCALE, "yuksek esik sirasi");
_Static_assert(PV_CAP_STEP < DUTY_RAMP_DOWN_PER_MS, "tavan dususu rampadan yavas olmali");
_Static_assert(DUTY_TO_CCR(PV_CAP_MIN) >= MEAS_VBUS_MIN_CCR && PV_CAP_MIN < DUTY_MAX_PERMILLE, "tavan tabani olculebilir olmali");
_Static_assert(C_RG_REL > 0u && C_RG_REL < C_RG_RISE && VBUS_BASE_FILT_SHIFT >= VBUS_UV_FILT_SHIFT && VBUS_BASE_FILT_SHIFT <= 16u, "rejen esikleri");
_Static_assert(DUTY_TO_CCR(DUTY_MIN_PERMILLE) >= MEAS_VBUS_MIN_CCR, "calisirken Vbus her duty'de olculebilmeli");
_Static_assert(VBUS_STALE_MS >= 2u && VBUS_UV_FILT_SHIFT <= 8u, "parametreler");

static volatile uint32_t s_sum, s_n;
static bool s_valid, s_hold, s_regen;
static uint32_t s_filt, s_base;
static uint32_t s_ms_avg, s_stale, s_cap = 1000u;
static uint32_t s_cut_ms, s_high_ms, s_ov_ms;

void pv_init(void)
{
    const uint32_t pm = irq_lock();
    s_sum = 0u; s_n = 0u;
    irq_unlock(pm);
    s_valid = false; s_hold = false; s_regen = false;
    s_filt = 0u; s_base = 0u; s_ms_avg = 0u; s_stale = VBUS_STALE_MS; s_cap = 1000u;
    s_cut_ms = 0u; s_high_ms = 0u; s_ov_ms = 0u;
}

void pv_sample(uint32_t raw) { s_sum += raw; s_n++; }

static void go_stale(void)
{
    s_valid = false;
    s_regen = false;   // s_hold kept: losing samples must not release an overvoltage hold
    s_cut_ms = 0u; s_high_ms = 0u; s_ov_ms = 0u;
}

pv_status_t pv_poll(uint32_t duty_now)
{
    uint32_t sum, n;
    const uint32_t pm = irq_lock();
    sum = s_sum; n = s_n; s_sum = 0u; s_n = 0u;
    irq_unlock(pm);

    if (n == 0u) {
        if (s_stale < VBUS_STALE_MS && ++s_stale >= VBUS_STALE_MS) go_stale();
        return s_hold ? PV_HOLD : (s_cap < 1000u ? PV_LIMITING : PV_OK);
    }

    s_ms_avg = sum / n;
    s_stale = 0u;
    if (!s_valid) {
        s_filt = s_ms_avg << VBUS_UV_FILT_SHIFT;
        s_base = s_ms_avg << VBUS_BASE_FILT_SHIFT;
        s_valid = true;
    } else {
        s_filt = s_filt - (s_filt >> VBUS_UV_FILT_SHIFT) + s_ms_avg;
        s_base = s_base - (s_base >> VBUS_BASE_FILT_SHIFT) + s_ms_avg;
    }
    const uint32_t v = s_filt >> VBUS_UV_FILT_SHIFT;
    const uint32_t b = s_base >> VBUS_BASE_FILT_SHIFT;
    if (s_ms_avg > b + C_RG_RISE) s_regen = true;
    else if (s_ms_avg < b + C_RG_REL) s_regen = false;

    pv_status_t st = PV_OK;
    if (s_ms_avg > C_OV) { if (++s_ov_ms >= VBUS_OV_STOP_MS) st = PV_STOP_OV; }
    else s_ov_ms = 0u;
    if (s_ms_avg > C_HIGH) {
        s_hold = true;
        if (++s_high_ms >= VBUS_HOLD_MAX_MS) st = PV_STOP_OV;
    } else {
        s_high_ms = 0u;
        if (s_ms_avg < C_HIGH_REL) s_hold = false;
    }

    if (v < C_CUT) { if (++s_cut_ms >= VBUS_CUTOFF_MS && st == PV_OK) st = PV_STOP_UV; }
    else s_cut_ms = 0u;
    if (v < C_LOW) {
        const uint32_t base = (s_cap < duty_now) ? s_cap : duty_now;
        s_cap = (base > PV_CAP_MIN + PV_CAP_STEP) ? base - PV_CAP_STEP : PV_CAP_MIN;
    } else if (v > C_LOW_REL && s_cap < 1000u) {
        s_cap = (s_cap + PV_CAP_RISE < 1000u) ? s_cap + PV_CAP_RISE : 1000u;
    }

    if (st != PV_OK) return st;
    if (s_hold) return PV_HOLD;
    return s_cap < 1000u ? PV_LIMITING : PV_OK;
}

uint32_t pv_cap(void)    { return s_cap; }
bool pv_hold(void)       { return s_hold; }
bool pv_regen(void)      { return s_regen || s_hold; }
bool pv_valid(void)      { return s_valid; }
uint32_t pv_mv(void)     { return meas_phase_mv(s_filt >> VBUS_UV_FILT_SHIFT); }
