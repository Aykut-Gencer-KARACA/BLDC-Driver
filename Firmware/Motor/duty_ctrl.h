#ifndef DUTY_CTRL_H
#define DUTY_CTRL_H

#include <stdbool.h>
#include <stdint.h>

typedef enum { DC_CAP_CURRENT = 0, DC_CAP_VOLTAGE, DC_CAP_TEMP, DC_CAP_COUNT } dc_cap_src_t;

void dc_init(void);

void dc_run(uint32_t start_permille);
void dc_set_min(uint32_t permille);   // lowest running duty from now on, dc_init() puts DUTY_MIN_PERMILLE back

void dc_stop(void);

void dc_set_target(uint32_t permille);
void dc_set_cap(dc_cap_src_t src, uint32_t max_permille);
void dc_hold_decrease(bool hold);
void dc_slow_decrease(bool slow);

uint32_t dc_step(void);
uint32_t dc_duty(void);
bool dc_running(void);
bool dc_stop_ready(void);

#endif
