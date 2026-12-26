#ifndef PROTECT_TEMP_H
#define PROTECT_TEMP_H

#include <stdbool.h>
#include <stdint.h>

typedef enum { TMP_OK = 0, TMP_LIMITING, TMP_STOP } tmp_status_t;

void tmp_init(void);
tmp_status_t tmp_poll(void);

bool tmp_valid(void);
bool tmp_dead(void);   // sensor reads keep failing: TMP_STOP is returned, report as a sensor fault
int32_t tmp_c10(void);
uint32_t tmp_cap(void);
bool tmp_start_ok(void);
bool tmp_cal_ok(void);
uint32_t tmp_raw(void);

void tmp_override(bool on, int32_t c10);

#endif
