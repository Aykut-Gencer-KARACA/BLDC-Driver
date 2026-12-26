#ifndef NVIC_H
#define NVIC_H

#include <stdbool.h>
#include <stdint.h>
#include "stm32f4xx.h"
#include "board_config.h"

typedef enum {
    NVIC_FAULT_NONE = 0,
    NVIC_FAULT_HARD,
    NVIC_FAULT_UNEXPECTED,
    NVIC_FAULT_NMI_OTHER,
} nvic_fault_t;

typedef struct {
    uint32_t magic;
    uint32_t type;
    uint32_t ipsr;
    uint32_t cfsr, hfsr, mmfar, bfar;
    uint32_t pc, lr, psr;
} nvic_fault_record_t;

void nvic_init(void);

bool nvic_fault_take(nvic_fault_record_t *out);

#endif
