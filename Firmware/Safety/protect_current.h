#ifndef PROTECT_CURRENT_H
#define PROTECT_CURRENT_H

#include <stdbool.h>
#include <stdint.h>

#define PC_CAP_STEP     20u
#define PC_CAP_RISE     2u
#define PC_STOP_MS      100u

typedef enum { PC_OK = 0, PC_LIMITING, PC_STOP } pc_status_t;

void pc_init(void);

void pc_awd_isr(void);
bool pc_awd_hit(uint32_t now_cyc);
bool pc_tripped(void);

void pc_sample(uint32_t shunt_raw);

pc_status_t pc_poll(uint32_t duty_now);
uint32_t pc_cap(void);
uint32_t pc_avg_ma(void);

void pc_clear(void);

#endif
