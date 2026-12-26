#ifndef MOTOR_SIM_H
#define MOTOR_SIM_H

#include <stdint.h>

typedef struct {
    uint32_t lock, load_ma;     // hold the rotor / extra load, set from the debugger
    uint32_t reserved[3];       // the PC app reads wind at a fixed offset
    uint32_t wind, wind_now;
    uint32_t pot_set;
} sim_ctl_t;

typedef struct {
    uint32_t state, rpm, duty, ma, vbus_mv, vbus_valid, starts;
} sim_view_t;

extern volatile sim_ctl_t g_sim;

int32_t sim_pot_raw(int32_t real);
void sim_init(void);
void sim_poll(void);   // every ms

#endif
