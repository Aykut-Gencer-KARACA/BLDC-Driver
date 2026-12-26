#ifndef THROTTLE_H
#define THROTTLE_H

#include <stdbool.h>
#include <stdint.h>

void thr_init(void);
void thr_update(uint32_t pot_raw);

uint32_t thr_permille(void);
bool thr_is_zero(void);
bool thr_armed(void);
void thr_disarm(void);

uint32_t thr_duty_permille(void);

#endif
