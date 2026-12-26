#ifndef MOTOR_CFG_H
#define MOTOR_CFG_H

#include <stdbool.h>
#include <stdint.h>
#include "board_config.h"

#define MCFG_MAGIC     0x32434647u
#define MCFG_MAGIC_V1  0x4D434647u   /* same record without the advance words */

// Stored by the PC app at MCFG_FLASH_ADDR, read once at boot: it cannot change while the motor turns.
typedef struct {
    uint32_t pole_pairs, kv;
    uint32_t duty_min;                      // permille
    uint32_t align_duty, ramp_duty;         // permille
    uint32_t ramp_start_us, ramp_decay;     // first step of the ramp, each next step = previous * decay / 1000
    uint32_t adv_low, adv_high;             // degrees: up to ADV_LOW_STEP_US and from ADV_HIGH_STEP_US on, linear between them
} mcfg_t;

typedef struct { uint32_t magic; mcfg_t v; uint32_t crc; } mcfg_store_t;   // crc32 (zlib) over v

typedef enum { MCFG_DEFAULT = 0, MCFG_STORED, MCFG_REJECTED } mcfg_status_t;

typedef struct { uint32_t ramp_end_us, ramp_close_us, sense_off_us; } mcfg_steps_t;   // scaled with KV x pole pairs: same back-EMF as the tuned motor

extern mcfg_t g_mcfg;
extern mcfg_steps_t g_msteps;

mcfg_status_t mcfg_load(const mcfg_store_t *f);
bool mcfg_valid(const mcfg_t *c);

#endif
