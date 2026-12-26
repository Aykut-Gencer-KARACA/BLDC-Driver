#ifndef SPEED_CTRL_H
#define SPEED_CTRL_H

#include <stdint.h>

#define SPD_KP_MILLI_MAX   500
#define SPD_KI_MICRO_MAX   5000

typedef struct { int32_t kp_milli, ki_micro; } spd_gains_t;
extern volatile spd_gains_t g_spd_gains;

void spd_reset(uint32_t duty_now_permille);
uint32_t spd_step(uint32_t target_rpm, uint32_t rpm_now, uint32_t duty_actual_permille);

#endif
