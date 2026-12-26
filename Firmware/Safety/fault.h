#ifndef FAULT_H
#define FAULT_H

#include <stdbool.h>
#include <stdint.h>

#define FAULT_HOLD_MS   1000u
#define FAULT_ZERO_MS   500u

typedef enum {
    FAULT_NONE = 0,
    FAULT_OVERCURRENT,
    FAULT_OVERCURRENT_AVG,
    FAULT_UNDERVOLTAGE,
    FAULT_OVERVOLTAGE,
    FAULT_STARTUP_SPINNING,
    FAULT_STARTUP_OVERCURRENT,
    FAULT_STARTUP_NO_ZC,
    FAULT_STALL,
    FAULT_CLOCK_CSS,
    FAULT_KILL_UNKNOWN,
    FAULT_OVERTEMP,
    FAULT_ADC_STALL,
    FAULT_CLOCK_INIT,
    FAULT_USER_STOP,
    FAULT_TEMP_SENSOR,
    FAULT_WDG_INIT,
    FAULT_COUNT
} fault_code_t;

typedef enum { FAULT_BOOT_NORMAL = 0, FAULT_BOOT_WATCHDOG, FAULT_BOOT_CRASH, FAULT_BOOT_BROWNOUT } fault_boot_t;

typedef enum { FAULT_EV_NONE = 0, FAULT_EV_PARKED, FAULT_EV_CLEARED } fault_ev_t;

void fault_init(void);
void fault_set_boot(fault_boot_t b);
fault_boot_t fault_boot(void);

void fault_raise(fault_code_t c);
fault_ev_t fault_poll(bool thr_zero);

bool fault_active(void);
fault_code_t fault_code(void);
fault_code_t fault_last(void);
uint32_t fault_count(fault_code_t c);
bool fault_parked(void);

#endif
