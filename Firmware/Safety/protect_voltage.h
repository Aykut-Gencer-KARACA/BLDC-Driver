#ifndef PROTECT_VOLTAGE_H
#define PROTECT_VOLTAGE_H

#include <stdbool.h>
#include <stdint.h>
#include "board_config.h"
#include "measure.h"

#define PV_CAP_STEP     2u
#define PV_CAP_RISE     1u

#define PV_CAP_MIN      ((MEAS_VBUS_MIN_CCR * DUTY_SCALE + PWM_ARR - 1u) / PWM_ARR + 5u)

typedef enum {
    PV_OK = 0,
    PV_LIMITING,
    PV_HOLD,
    PV_STOP_UV,
    PV_STOP_OV,
} pv_status_t;

void pv_init(void);

void pv_sample(uint32_t raw);

pv_status_t pv_poll(uint32_t duty_now);

uint32_t pv_cap(void);
bool pv_hold(void);
bool pv_regen(void);
bool pv_valid(void);
uint32_t pv_mv(void);

#endif
