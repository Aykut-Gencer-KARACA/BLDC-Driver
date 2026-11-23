#include "protect_temp.h"
#include "adc.h"
#include "board_config.h"
#include "stm32f4xx_ll_adc.h"

#define TS_CAL1_ADDR   ((const volatile uint16_t *)0x1FFF7A2Cu)
#define TS_CAL2_ADDR   ((const volatile uint16_t *)0x1FFF7A2Eu)
#define PERIOD_MS      10u
#define FILT_SHIFT     3u
#define TIMEOUT_MS     5u

_Static_assert(TEMP_REARM_C < TEMP_LIMIT_C && TEMP_LIMIT_C < TEMP_STOP_C, "sicaklik esik sirasi");

static int32_t s_cal1, s_cal2;
static bool s_cal_ok, s_valid, s_busy, s_ovr;
static int32_t s_filt, s_ovr_c10;
static uint32_t s_ms, s_wait, s_raw, s_cap = 1000u;

void tmp_init(void)
{
    const int32_t c1 = *TS_CAL1_ADDR, c2 = *TS_CAL2_ADDR;

    s_cal_ok = c1 > 800 && c1 < 1150 && c2 > c1 + 150 && c2 < 1450;
    s_cal1 = s_cal_ok ? c1 : 959; s_cal2 = s_cal_ok ? c2 : 1207;

    LL_ADC_SetCommonPathInternalCh(ADC123_COMMON, LL_ADC_PATH_INTERNAL_TEMPSENSOR);
    LL_ADC_REG_SetSequencerLength(ADC1, LL_ADC_REG_SEQ_SCAN_DISABLE);
    LL_ADC_REG_SetSequencerRanks(ADC1, LL_ADC_REG_RANK_1, LL_ADC_CHANNEL_TEMPSENSOR);
    LL_ADC_SetChannelSamplingTime(ADC1, LL_ADC_CHANNEL_TEMPSENSOR, LL_ADC_SAMPLINGTIME_480CYCLES);
    LL_ADC_REG_SetTriggerSource(ADC1, LL_ADC_REG_TRIG_SOFTWARE);
    LL_ADC_REG_SetContinuousMode(ADC1, LL_ADC_REG_CONV_SINGLE);
    ADC1->CR1 &= ~ADC_CR1_EOCIE;
    ADC1->SR = ~(ADC_SR_EOC | ADC_SR_STRT);
    s_valid = false; s_busy = false; s_ovr = false;
    s_ms = PERIOD_MS - 1u;
    s_wait = 0u; s_cap = 1000u;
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
    if (s_busy) {
        if (ADC1->SR & ADC_SR_EOC) {
            s_raw = ADC1->DR & 0xFFFu;
            s_busy = false;
            const int32_t c10 = raw_to_c10(s_raw);
            if (!s_valid) { s_filt = c10 * (1 << FILT_SHIFT); s_valid = true; }
            else s_filt += c10 - s_filt / (1 << FILT_SHIFT);
        } else if (++s_wait > TIMEOUT_MS) {
            s_busy = false;
        }
    }
    if (++s_ms >= PERIOD_MS && !s_busy) {
        s_ms = 0u; s_wait = 0u; s_busy = true;
        ADC1->CR2 |= ADC_CR2_SWSTART;
    }

    if (!s_valid && !s_ovr) { s_cap = 1000u; return TMP_OK; }
    const int32_t c = tmp_c10();
    evaluate(c);
    if (c >= TEMP_STOP_C * 10) return TMP_STOP;
    return s_cap < 1000u ? TMP_LIMITING : TMP_OK;
}

bool tmp_valid(void) { return s_valid || s_ovr; }
int32_t tmp_c10(void) { return s_ovr ? s_ovr_c10 : s_filt / (1 << FILT_SHIFT); }
uint32_t tmp_cap(void) { return s_cap; }
bool tmp_start_ok(void) { return !tmp_valid() || tmp_c10() < TEMP_REARM_C * 10; }
bool tmp_cal_ok(void) { return s_cal_ok; }
uint32_t tmp_raw(void) { return s_raw; }
void tmp_override(bool on, int32_t c10) { s_ovr = on; s_ovr_c10 = c10; }
