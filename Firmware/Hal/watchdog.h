#ifndef WATCHDOG_H
#define WATCHDOG_H

#include <stdbool.h>
#include <stdint.h>
#include "stm32f4xx.h"
#include "board_config.h"

typedef enum {
    WDG_RST_UNKNOWN = 0,
    WDG_RST_POWER_ON,
    WDG_RST_BROWN_OUT,
    WDG_RST_IWDG,
    WDG_RST_WWDG,
    WDG_RST_SOFTWARE,
    WDG_RST_LOW_POWER,
    WDG_RST_PIN,
} wdg_reset_t;

wdg_reset_t wdg_reset_cause(void);
uint32_t wdg_reset_flags(void);

bool wdg_init(void);

static inline void wdg_feed(void) { IWDG->KR = 0xAAAAu; }

#endif
