#include "watchdog.h"
#include "stm32f4xx_ll_system.h"

#define IWDG_KEY_START   0xCCCCu
#define IWDG_KEY_ACCESS  0x5555u
#define IWDG_KEY_RELOAD  0xAAAAu

_Static_assert(IWDG_PRESCALER_DIV == 4u, "PR = 0 (/4) varsayiliyor");
_Static_assert(IWDG_RELOAD >= 1u && IWDG_RELOAD <= 0xFFFu, "RLR 12 bit");

_Static_assert((IWDG_RELOAD + 1u) * IWDG_PRESCALER_DIV * 1000u / 47000u >= IWDG_TIMEOUT_MIN_MS,
               "IWDG_TIMEOUT_MIN_MS LSI = 47 kHz durumuna gore hesaplanmali");

static bool s_read;
static uint32_t s_flags;

uint32_t wdg_reset_flags(void)
{
    if (!s_read) {
        s_flags = RCC->CSR & 0xFF000000u & ~RCC_CSR_RMVF;
        RCC->CSR |= RCC_CSR_RMVF;
        s_read = true;
    }
    return s_flags;
}

wdg_reset_t wdg_reset_cause(void)
{
    const uint32_t f = wdg_reset_flags();
    if (f & RCC_CSR_IWDGRSTF) return WDG_RST_IWDG;
    if (f & RCC_CSR_WWDGRSTF) return WDG_RST_WWDG;
    if (f & RCC_CSR_LPWRRSTF) return WDG_RST_LOW_POWER;
    if (f & RCC_CSR_SFTRSTF)  return WDG_RST_SOFTWARE;
    if (f & RCC_CSR_PORRSTF)  return WDG_RST_POWER_ON;
    if (f & RCC_CSR_BORRSTF)  return WDG_RST_BROWN_OUT;
    if (f & RCC_CSR_PINRSTF)  return WDG_RST_PIN;
    return WDG_RST_UNKNOWN;
}

bool wdg_init(void)
{
    LL_DBGMCU_APB1_GRP1_FreezePeriph(LL_DBGMCU_APB1_GRP1_IWDG_STOP);
    IWDG->KR = IWDG_KEY_START;
    IWDG->KR = IWDG_KEY_ACCESS;
    IWDG->PR = 0u;
    IWDG->RLR = IWDG_RELOAD;

    bool ok = false;
    for (uint32_t i = 0; i < 50000u; i++) {
        if ((IWDG->SR & (IWDG_SR_PVU | IWDG_SR_RVU)) == 0u) { ok = true; break; }
    }
    IWDG->KR = IWDG_KEY_RELOAD;
    return ok;
}
