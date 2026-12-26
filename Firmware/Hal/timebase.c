#include "timebase.h"
#include "irq_lock.h"
#include "stm32f4xx_ll_bus.h"
#include "stm32f4xx_ll_system.h"

_Static_assert(TIM_APB1_CLK_HZ / (TIM2_PSC + 1u) == TIM2_TICK_HZ, "TIM2 saati 1 MHz olmali");
_Static_assert(TIM2_TICK_HZ == 1000000u, "tb_* API'si mikrosaniye varsayar");

void tb_init(void)
{
    LL_APB1_GRP1_EnableClock(LL_APB1_GRP1_PERIPH_TIM2);
    LL_APB1_GRP1_ForceReset(LL_APB1_GRP1_PERIPH_TIM2);
    LL_APB1_GRP1_ReleaseReset(LL_APB1_GRP1_PERIPH_TIM2);
    LL_DBGMCU_APB1_GRP1_FreezePeriph(LL_DBGMCU_APB1_GRP1_TIM2_STOP);

    TIM2->CR1 = 0;
    TIM2->PSC = TIM2_PSC;
    TIM2->ARR = 0xFFFFFFFFu;
    TIM2->CCMR1 = 0;
    TIM2->CCER = 0;
    TIM2->DIER = 0;
    TIM2->EGR = TIM_EGR_UG;
    TIM2->SR = 0;
    TIM2->CR1 = TIM_CR1_CEN;
}

void tb_schedule_at(uint32_t t)
{
    const uint32_t pm = irq_lock();
    TIM2->DIER &= ~TIM_DIER_CC1IE;
    TIM2->CCR1 = t;
    TIM2->SR = ~TIM_SR_CC1IF;
    TIM2->DIER |= TIM_DIER_CC1IE;

    if ((int32_t)(t - TIM2->CNT) <= 0) TIM2->EGR = TIM_EGR_CC1G;
    irq_unlock(pm);
}

void tb_cancel(void)
{
    const uint32_t pm = irq_lock();
    TIM2->DIER &= ~TIM_DIER_CC1IE;
    TIM2->SR = ~TIM_SR_CC1IF;
    irq_unlock(pm);
    NVIC_ClearPendingIRQ(TIM2_IRQn);
}

void tb_delay_us(uint32_t us)
{
    const uint32_t t0 = tb_now();
    while ((tb_now() - t0) <= us) { }
}
