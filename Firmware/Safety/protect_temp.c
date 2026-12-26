#include "protect_temp.h"
#include "adc.h"
#include "board_config.h"
#include "clock.h"
#include "stm32f4xx_ll_adc.h"

#define TS_CAL1_ADDR   ((const volatile uint16_t *)0x1FFF7A2Cu)
#define TS_CAL2_ADDR   ((const volatile uint16_t *)0x1FFF7A2Eu)
#define PERIOD_MS      10u
#define FILT_SHIFT     3u
#define TEMP_READ_MAX_US 80u
#define DEAD_READS     20u   /* 200 ms of failed reads */

_Static_assert(TEMP_REARM_C < TEMP_LIMIT_C && TEMP_LIMIT_C < TEMP_STOP_C, "sicaklik esik sirasi");

static int32_t s_cal1, s_cal2;
static bool s_cal_ok, s_valid, s_ovr;
static int32_t s_filt, s_ovr_c10;
static uint32_t s_ms, s_fails, s_raw, s_cap = 1000u;

void tmp_init(void)
{
    const int32_t c1 = *TS_CAL1_ADDR, c2 = *TS_CAL2_ADDR;

    s_cal_ok = c1 > 800 && c1 < 1150 && c2 > c1 + 150 && c2 < 1450;
    s_cal1 = s_cal_ok ? c1 : 959; s_cal2 = s_cal_ok ? c2 : 1207;

    LL_ADC_SetCommonPathInternalCh(ADC123_COMMON, LL_ADC_PATH_INTERNAL_TEMPSENSOR);
    LL_ADC_SetChannelSamplingTime(ADC1, LL_ADC_CHANNEL_TEMPSENSOR, LL_ADC_SAMPLINGTIME_480CYCLES);
    ADC1->CR1 &= ~ADC_CR1_EOCIE;
    s_valid = false; s_ovr = false;
    s_ms = PERIOD_MS - 1u;
    s_fails = 0u; s_cap = 1000u;
}

static void shunt_resume(void)
{
    ADC1->SQR3 = AIN_SHUNT_A_CH;
    ADC1->CR2 |= ADC_CR2_CONT;
    ADC1->CR2 |= ADC_CR2_SWSTART;
}

// Synchronous. An injected group (every 33 us) restarts the 23.4 us conversion from zero, so it can take 23.4 + 3.9 + 23.4 = 51 us,
// or 65 us around the Vbus sample of off-time sensing, where two groups come 18 us apart.
// Meanwhile shunt A is still sampled by the injected group, whose period is below I_TRIP_CONFIRM_US.
static bool temp_read(uint32_t *raw)
{
    ADC1->CR2 &= ~ADC_CR2_CONT;
    ADC1->SR = ~ADC_SR_EOC;
    uint32_t t0 = clock_cycles();
    while (!(ADC1->SR & ADC_SR_EOC) && clock_cycles() - t0 < SystemCoreClock / 100000u) { }
    ADC1->SQR3 = __LL_ADC_CHANNEL_TO_DECIMAL_NB(LL_ADC_CHANNEL_TEMPSENSOR);
    ADC1->SR = ~ADC_SR_EOC;
    ADC1->CR2 |= ADC_CR2_SWSTART;
    t0 = clock_cycles();
    while (!(ADC1->SR & ADC_SR_EOC) && clock_cycles() - t0 < SystemCoreClock / 1000000u * TEMP_READ_MAX_US) { }
    const bool ok = (ADC1->SR & ADC_SR_EOC) != 0u;
    if (ok) *raw = ADC1->DR & 0xFFFu;
    shunt_resume();
    return ok;
}

static int32_t raw_to_c10(uint32_t raw)
{
    const uint32_t vdda = adc_vdda_mv();
    const int32_t r33 = (vdda > 2400u && vdda < 3700u) ? (int32_t)(raw * vdda / ADC_VREF_MV) : (int32_t)raw;
    return 300 + (r33 - s_cal1) * 800 / (s_cal2 - s_cal1);
}

static void evaluate(int32_t c10)
{
    const int32_t lim = TEMP_LIMIT_C * 10, stop = TEMP_STOP_C * 10;
    if (c10 <= lim) { s_cap = 1000u; return; }
    if (c10 >= stop) { s_cap = DUTY_MIN_PERMILLE; return; }
    s_cap = 1000u - (uint32_t)((c10 - lim) * (int32_t)(1000u - DUTY_MIN_PERMILLE) / (stop - lim));
}

tmp_status_t tmp_poll(void)
{
    if (++s_ms >= PERIOD_MS) {
        s_ms = 0u;
        if (temp_read(&s_raw)) {
            s_fails = 0u;
            const int32_t c10 = raw_to_c10(s_raw);
            if (!s_valid) { s_filt = c10 * (1 << FILT_SHIFT); s_valid = true; }
            else s_filt += c10 - s_filt / (1 << FILT_SHIFT);
        } else if (s_fails < DEAD_READS) s_fails++;
    }

    if (s_ovr) { evaluate(s_ovr_c10); return s_ovr_c10 >= TEMP_STOP_C * 10 ? TMP_STOP : (s_cap < 1000u ? TMP_LIMITING : TMP_OK); }
    if (s_fails >= DEAD_READS) { s_cap = DUTY_MIN_PERMILLE; return TMP_STOP; }   // sensor dead: fail safe, never silently off
    if (!s_valid) { s_cap = 1000u; return TMP_OK; }
    const int32_t c = tmp_c10();
    evaluate(c);
    if (c >= TEMP_STOP_C * 10) return TMP_STOP;
    return s_cap < 1000u ? TMP_LIMITING : TMP_OK;
}

bool tmp_dead(void) { return !s_ovr && s_fails >= DEAD_READS; }
bool tmp_valid(void) { return s_valid || s_ovr; }
int32_t tmp_c10(void) { return s_ovr ? s_ovr_c10 : s_filt / (1 << FILT_SHIFT); }
uint32_t tmp_cap(void) { return s_cap; }
bool tmp_start_ok(void) { return s_ovr ? s_ovr_c10 < TEMP_REARM_C * 10 : (s_fails < DEAD_READS && (!s_valid || tmp_c10() < TEMP_REARM_C * 10)); }
bool tmp_cal_ok(void) { return s_cal_ok; }
uint32_t tmp_raw(void) { return s_raw; }
void tmp_override(bool on, int32_t c10) { s_ovr = on; s_ovr_c10 = c10; }
