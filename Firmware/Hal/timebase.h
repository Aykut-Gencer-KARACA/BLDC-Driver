#ifndef TIMEBASE_H
#define TIMEBASE_H

#include <stdbool.h>
#include <stdint.h>
#include "stm32f4xx.h"
#include "board_config.h"

void tb_init(void);

static inline uint32_t tb_now(void) { return TIM2->CNT; }

void tb_schedule_at(uint32_t t);
static inline void tb_schedule_in(uint32_t us) { tb_schedule_at(tb_now() + us); }

void tb_cancel(void);

static inline bool tb_pending(void) { return (TIM2->DIER & TIM_DIER_CC1IE) != 0u; }

static inline bool tb_take(void)
{

    bool hit = false;
    const uint32_t pm = __get_PRIMASK();
    __disable_irq();
    if ((TIM2->SR & TIM_SR_CC1IF) && (TIM2->DIER & TIM_DIER_CC1IE)) {
        TIM2->DIER &= ~TIM_DIER_CC1IE;
        TIM2->SR = ~TIM_SR_CC1IF;
        hit = true;
    }
    __set_PRIMASK(pm);
    return hit;
}

void tb_delay_us(uint32_t us);

#endif
