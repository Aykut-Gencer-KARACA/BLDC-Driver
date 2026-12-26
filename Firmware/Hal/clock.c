#include "clock.h"
#include "board_config.h"
#include "stm32f4xx_ll_bus.h"
#include "stm32f4xx_ll_pwr.h"
#include "stm32f4xx_ll_rcc.h"
#include "stm32f4xx_ll_system.h"
#include "stm32f4xx_ll_utils.h"

#define HSI_HZ               16000000u
#define HSE_TIMEOUT_MS       5u
#define PLL_TIMEOUT_MS       2u
#define SWITCH_TIMEOUT_MS    1u
_Static_assert(HSE_TIMEOUT_MS + 2u * PLL_TIMEOUT_MS + SWITCH_TIMEOUT_MS < IWDG_TIMEOUT_MIN_MS,
               "saat zaman asimlari IWDG'den kisa olmali");

static volatile bool s_css_failed;

static bool wait_flag(uint32_t (*is_set)(void), uint32_t timeout_ms, uint32_t clk_hz)
{
    const uint32_t t0 = DWT->CYCCNT, limit = timeout_ms * (clk_hz / 1000u);
    while (!is_set()) {
        if ((DWT->CYCCNT - t0) > limit) return false;
    }
    return true;
}

static uint32_t pll_is_off(void) { return !LL_RCC_PLL_IsReady(); }
static uint32_t sws_is_pll(void) { return LL_RCC_GetSysClkSource() == LL_RCC_SYS_CLKSOURCE_STATUS_PLL; }

clock_status_t clock_init(void)
{
    CoreDebug->DEMCR |= CoreDebug_DEMCR_TRCENA_Msk;
    DWT->CTRL |= DWT_CTRL_CYCCNTENA_Msk;

    if (LL_RCC_GetSysClkSource() != LL_RCC_SYS_CLKSOURCE_STATUS_HSI) return CLOCK_ERR_SWITCH;

    if (RCC->CR & RCC_CR_PLLON) {
        LL_RCC_PLL_Disable();
        if (!wait_flag(pll_is_off, PLL_TIMEOUT_MS, HSI_HZ)) return CLOCK_ERR_PLL;
    }

    LL_RCC_HSE_Enable();
    if (!wait_flag(LL_RCC_HSE_IsReady, HSE_TIMEOUT_MS, HSI_HZ)) {
        LL_RCC_HSE_Disable();
        return CLOCK_ERR_HSE;
    }

    LL_APB1_GRP1_EnableClock(LL_APB1_GRP1_PERIPH_PWR);
    LL_PWR_SetRegulVoltageScaling(LL_PWR_REGU_VOLTAGE_SCALE1);

    _Static_assert(LL_FLASH_LATENCY_5 == FLASH_WAIT_STATES, "flash bekleme sabiti");
    LL_FLASH_SetLatency(LL_FLASH_LATENCY_5);
    if (LL_FLASH_GetLatency() != FLASH_WAIT_STATES) return CLOCK_ERR_FREQ;
    LL_FLASH_EnablePrefetch();
    LL_FLASH_EnableInstCache();
    LL_FLASH_EnableDataCache();

    _Static_assert(PLL_M == 4u && PLL_P == 2u && PLL_Q == 7u, "asagidaki LL sabitleri board_config ile ayni olmali");
    LL_RCC_PLL_ConfigDomain_SYS(LL_RCC_PLLSOURCE_HSE, LL_RCC_PLLM_DIV_4, PLL_N, LL_RCC_PLLP_DIV_2);
    LL_RCC_PLL_ConfigDomain_48M(LL_RCC_PLLSOURCE_HSE, LL_RCC_PLLM_DIV_4, PLL_N, LL_RCC_PLLQ_DIV_7);
    LL_RCC_PLL_Enable();
    if (!wait_flag(LL_RCC_PLL_IsReady, PLL_TIMEOUT_MS, HSI_HZ)) {
        LL_RCC_PLL_Disable();
        return CLOCK_ERR_PLL;
    }

    _Static_assert(APB1_DIV == 4u && APB2_DIV == 2u, "asagidaki LL sabitleri board_config ile ayni olmali");
    LL_RCC_SetAHBPrescaler(LL_RCC_SYSCLK_DIV_1);
    LL_RCC_SetAPB1Prescaler(LL_RCC_APB1_DIV_4);
    LL_RCC_SetAPB2Prescaler(LL_RCC_APB2_DIV_2);
    LL_RCC_SetSysClkSource(LL_RCC_SYS_CLKSOURCE_PLL);
    if (!wait_flag(sws_is_pll, SWITCH_TIMEOUT_MS, HSI_HZ)) return CLOCK_ERR_SWITCH;

    LL_RCC_HSE_EnableCSS();

    LL_SetSystemCoreClock(SYSCLK_HZ);

    LL_RCC_ClocksTypeDef c;
    LL_RCC_GetSystemClocksFreq(&c);
    if (c.SYSCLK_Frequency != SYSCLK_HZ || c.HCLK_Frequency != HCLK_HZ ||
        c.PCLK1_Frequency != PCLK1_HZ || c.PCLK2_Frequency != PCLK2_HZ) {
        return CLOCK_ERR_FREQ;
    }
    return CLOCK_OK;
}

bool clock_css_nmi(void)
{
    if (LL_RCC_IsActiveFlag_HSECSS()) {
        LL_RCC_ClearFlag_HSECSS();
        s_css_failed = true;
        SystemCoreClock = HSI_HZ;
        return true;
    }
    return false;
}

bool clock_css_failed(void) { return s_css_failed; }
