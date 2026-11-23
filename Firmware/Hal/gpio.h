#ifndef GPIO_H
#define GPIO_H

#include <stdbool.h>
#include "stm32f4xx.h"
#include "board_config.h"

void gpio_init(void);

bool gpio_lock_pwm_pins(void);

static inline void gpio_dbg_set(void)    { DBG_PIN_PORT->BSRR = 1u << DBG_PIN; }
static inline void gpio_dbg_clear(void)  { DBG_PIN_PORT->BSRR = 1u << (DBG_PIN + 16u); }

#endif
