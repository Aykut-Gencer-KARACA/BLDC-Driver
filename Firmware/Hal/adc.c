#include "adc.h"
#include "clock.h"
#include "irq_lock.h"
#include "stm32f4xx_ll_adc.h"
#include "stm32f4xx_ll_bus.h"

static uint32_t s_vdda_mv;
static bool s_sw_trigger;

static uint32_t ll_channel(uint32_t n)
{
    static const uint32_t tab[19] = {
        LL_ADC_CHANNEL_0, LL_ADC_CHANNEL_1, LL_ADC_CHANNEL_2, LL_ADC_CHANNEL_3, LL_ADC_CHANNEL_4,
        LL_ADC_CHANNEL_5, LL_ADC_CHANNEL_6, LL_ADC_CHANNEL_7, LL_ADC_CHANNEL_8, LL_ADC_CHANNEL_9,
        LL_ADC_CHANNEL_10, LL_ADC_CHANNEL_11, LL_ADC_CHANNEL_12, LL_ADC_CHANNEL_13, LL_ADC_CHANNEL_14,
        LL_ADC_CHANNEL_15, LL_ADC_CHANNEL_16, LL_ADC_CHANNEL_17, LL_ADC_CHANNEL_18 };
    return tab[n];
}

static void wait_us(uint32_t us)
{
    const uint32_t t0 = clock_cycles(), n = us * (SystemCoreClock / 1000000u);
    while ((clock_cycles() - t0) < n) { }
}

static uint32_t measure_vdda_mv(void)
{
    LL_ADC_SetCommonPathInternalCh(ADC123_COMMON, LL_ADC_PATH_INTERNAL_VREFINT);
    LL_ADC_REG_SetSequencerLength(ADC1, LL_ADC_REG_SEQ_SCAN_DISABLE);
    LL_ADC_REG_SetSequencerRanks(ADC1, LL_ADC_REG_RANK_1, LL_ADC_CHANNEL_VREFINT);
    LL_ADC_SetChannelSamplingTime(ADC1, LL_ADC_CHANNEL_VREFINT, LL_ADC_SAMPLINGTIME_480CYCLES);
    LL_ADC_REG_SetTriggerSource(ADC1, LL_ADC_REG_TRIG_SOFTWARE);
    LL_ADC_Enable(ADC1);
    wait_us(20);
    uint32_t sum = 0, n = 0;
    for (int i = 0; i < 8; i++) {
        LL_ADC_REG_StartConversionSWStart(ADC1);
        const uint32_t t0 = clock_cycles();
        while (!LL_ADC_IsActiveFlag_EOCS(ADC1)) {
            if (clock_cycles() - t0 > SystemCoreClock / 10000u) break;
        }
        if (LL_ADC_IsActiveFlag_EOCS(ADC1)) { sum += LL_ADC_REG_ReadConversionData12(ADC1); n++; }
    }
    LL_ADC_Disable(ADC1);
    LL_ADC_SetCommonPathInternalCh(ADC123_COMMON, LL_ADC_PATH_INTERNAL_NONE);
    LL_ADC_REG_SetSequencerRanks(ADC1, LL_ADC_REG_RANK_1, LL_ADC_CHANNEL_0);
    const uint32_t raw = n ? sum / n : 0u, cal = *VREFINT_CAL_ADDR;
    return raw ? (ADC_VREF_MV * cal) / raw : 0u;
}

static void setup_injected(ADC_TypeDef *adc, uint32_t r1, uint32_t r2, uint32_t r3)
{
    LL_ADC_SetResolution(adc, LL_ADC_RESOLUTION_12B);
    LL_ADC_SetDataAlignment(adc, LL_ADC_DATA_ALIGN_RIGHT);
    LL_ADC_SetSequencersScanMode(adc, LL_ADC_SEQ_SCAN_ENABLE);

    LL_ADC_INJ_SetSequencerLength(adc, LL_ADC_INJ_SEQ_SCAN_ENABLE_3RANKS);
    LL_ADC_INJ_SetSequencerRanks(adc, LL_ADC_INJ_RANK_1, ll_channel(r1));
    LL_ADC_INJ_SetSequencerRanks(adc, LL_ADC_INJ_RANK_2, ll_channel(r2));
    LL_ADC_INJ_SetSequencerRanks(adc, LL_ADC_INJ_RANK_3, ll_channel(r3));
    _Static_assert(ADC_SAMPLE_CYCLES == 15u, "asagidaki LL sabiti board_config ile ayni olmali");
    LL_ADC_SetChannelSamplingTime(adc, ll_channel(r1), LL_ADC_SAMPLINGTIME_15CYCLES);
    LL_ADC_SetChannelSamplingTime(adc, ll_channel(r2), LL_ADC_SAMPLINGTIME_15CYCLES);
    LL_ADC_SetChannelSamplingTime(adc, ll_channel(r3), LL_ADC_SAMPLINGTIME_15CYCLES);
    adc->CR2 &= ~(ADC_CR2_JEXTEN | ADC_CR2_JEXTSEL);
    LL_ADC_SetAnalogWDThresholds(adc, LL_ADC_AWD_THRESHOLD_HIGH, I_TRIP_COUNTS);
    LL_ADC_SetAnalogWDThresholds(adc, LL_ADC_AWD_THRESHOLD_LOW, 0);
}

static void setup_regular_shunt(ADC_TypeDef *adc, uint32_t ch)
{
    LL_ADC_REG_SetSequencerLength(adc, LL_ADC_REG_SEQ_SCAN_DISABLE);
    LL_ADC_REG_SetSequencerRanks(adc, LL_ADC_REG_RANK_1, ll_channel(ch));
    LL_ADC_REG_SetTriggerSource(adc, LL_ADC_REG_TRIG_SOFTWARE);
    LL_ADC_REG_SetContinuousMode(adc, LL_ADC_REG_CONV_CONTINUOUS);
}

void adc_init(void)
{
    LL_APB2_GRP1_EnableClock(LL_APB2_GRP1_PERIPH_ADC1 | LL_APB2_GRP1_PERIPH_ADC2 | LL_APB2_GRP1_PERIPH_ADC3);
    LL_APB2_GRP1_ForceReset(LL_APB2_GRP1_PERIPH_ADC);
    LL_APB2_GRP1_ReleaseReset(LL_APB2_GRP1_PERIPH_ADC);
    _Static_assert(ADC_PRESCALER == 4u, "asagidaki LL sabiti board_config ile ayni olmali");
    LL_ADC_SetCommonClock(ADC123_COMMON, LL_ADC_CLOCK_SYNC_PCLK_DIV4);

    s_vdda_mv = measure_vdda_mv();

    setup_injected(ADC1, ADC1_RANK1_CH, ADC1_RANK2_CH, ADC1_RANK3_CH);
    setup_injected(ADC2, ADC2_RANK1_CH, ADC2_RANK2_CH, ADC2_RANK3_CH);
    setup_injected(ADC3, ADC3_RANK1_CH, ADC3_RANK2_CH, ADC3_RANK3_CH);

    setup_regular_shunt(ADC1, AIN_SHUNT_A_CH);
    setup_regular_shunt(ADC2, AIN_SHUNT_B_CH);
    setup_regular_shunt(ADC3, AIN_SHUNT_C_CH);

    LL_ADC_SetAnalogWDMonitChannels(ADC1, LL_ADC_AWD_CHANNEL_0_REG_INJ);
    LL_ADC_SetAnalogWDMonitChannels(ADC2, LL_ADC_AWD_CHANNEL_2_REG_INJ);
    LL_ADC_SetAnalogWDMonitChannels(ADC3, LL_ADC_AWD_CHANNEL_10_REG_INJ);
    _Static_assert(AIN_SHUNT_A_CH == 0u && AIN_SHUNT_B_CH == 2u && AIN_SHUNT_C_CH == 10u,
                   "AWD kanal sabitleri sont kanallariyla ayni olmali");

    LL_ADC_SetMultimode(ADC123_COMMON, LL_ADC_MULTI_TRIPLE_INJ_SIMULT);
    LL_ADC_EnableIT_JEOS(ADC1);

    LL_ADC_Enable(ADC1); LL_ADC_Enable(ADC2); LL_ADC_Enable(ADC3);
    wait_us(5);
    LL_ADC_REG_StartConversionSWStart(ADC1);
    LL_ADC_REG_StartConversionSWStart(ADC2);
    LL_ADC_REG_StartConversionSWStart(ADC3);
    s_sw_trigger = true;
}

void adc_start(void) { adc_set_software_trigger(false); }

void adc_set_software_trigger(bool sw)
{
    if (sw) {
        ADC1->CR2 &= ~ADC_CR2_JEXTEN;
    } else {
        LL_ADC_INJ_SetTriggerSource(ADC1, LL_ADC_INJ_TRIG_EXT_TIM1_CH4);
        LL_ADC_INJ_StartConversionExtTrig(ADC1, LL_ADC_INJ_TRIG_EXT_RISING);
    }
    s_sw_trigger = sw;
}

void adc_sw_start(void)
{
    if (s_sw_trigger && !(ADC1->SR & ADC_SR_JSTRT)) ADC1->CR2 |= ADC_CR2_JSWSTART;
}

void adc_awd_arm(void)
{
    const uint32_t pm = irq_lock();   // an ISR disarm must not be undone by this read-modify-write
    ADC1->SR = ~ADC_SR_AWD; ADC2->SR = ~ADC_SR_AWD; ADC3->SR = ~ADC_SR_AWD;
    if (AWD_ADC_MASK & 1u) LL_ADC_EnableIT_AWD1(ADC1);
    if (AWD_ADC_MASK & 2u) LL_ADC_EnableIT_AWD1(ADC2);
    if (AWD_ADC_MASK & 4u) LL_ADC_EnableIT_AWD1(ADC3);
    irq_unlock(pm);
}

void adc_awd_disarm(void)
{
    LL_ADC_DisableIT_AWD1(ADC1); LL_ADC_DisableIT_AWD1(ADC2); LL_ADC_DisableIT_AWD1(ADC3);
}

uint32_t adc_vdda_mv(void) { return s_vdda_mv; }
