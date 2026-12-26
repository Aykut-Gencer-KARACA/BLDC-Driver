#ifndef IRQ_LOCK_H
#define IRQ_LOCK_H

#include <stdint.h>
#include "stm32f4xx.h"

static inline uint32_t irq_lock(void)
{
    const uint32_t pm = __get_PRIMASK();
    __disable_irq();
    return pm;
}

static inline void irq_unlock(uint32_t pm) { __set_PRIMASK(pm); }

#endif
