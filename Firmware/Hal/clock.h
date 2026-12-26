#ifndef CLOCK_H
#define CLOCK_H

#include <stdbool.h>
#include <stdint.h>
#include "stm32f4xx.h"

typedef enum {
    CLOCK_OK = 0,
    CLOCK_ERR_HSE,
    CLOCK_ERR_PLL,
    CLOCK_ERR_SWITCH,
    CLOCK_ERR_FREQ,
} clock_status_t;

clock_status_t clock_init(void);

bool clock_css_nmi(void);

bool clock_css_failed(void);

static inline uint32_t clock_cycles(void) { return DWT->CYCCNT; }

#endif
