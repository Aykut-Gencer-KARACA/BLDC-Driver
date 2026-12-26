#ifndef COMMAND_H
#define COMMAND_H

#include <stdbool.h>
#include <stdint.h>

#define CMD_MAGIC           0xC0DE5EEDu
#define CMD_HB_TIMEOUT_MS   300u
#define CMD_RPM_MAX         20000u
#define CMD_STOP_MAGIC      0x5704C0DEu

typedef enum { CMD_SRC_POT = 0, CMD_SRC_DUTY, CMD_SRC_RPM, CMD_SRC_COUNT } cmd_src_t;

typedef struct {
    uint32_t magic;
    uint32_t src;
    uint32_t value;
    uint32_t heartbeat;
    uint32_t stop;
    uint32_t dir;
} cmd_link_t;
extern volatile cmd_link_t g_cmd;

void cmd_init(void);
void cmd_update(int32_t pot_raw);

cmd_src_t cmd_source(void);
bool cmd_armed(void);
bool cmd_is_zero(void);
bool cmd_want(void);
uint32_t cmd_duty_permille(void);
uint32_t cmd_rpm_target(void);
void cmd_disarm(void);
uint32_t cmd_link_losses(void);
bool cmd_stop_requested(void);
bool cmd_reverse(void);

#define CMD_ARM_POT_ZERO   1u
#define CMD_ARM_POT_ARMED  2u
#define CMD_ARM_APP_ARMED  4u
uint32_t cmd_arm_flags(void);

#endif
