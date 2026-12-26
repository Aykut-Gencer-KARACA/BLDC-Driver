#include "motor_sim.h"
#ifdef MOTOR_SIM
#include "board_config.h"
#include "motor_plant.h"

volatile sim_ctl_t g_sim;

int32_t sim_pot_raw(int32_t real)
{
    const uint32_t p = g_sim.pot_set;
    if (p == 0u || real < 0) return real;
    return (int32_t)(((p > 1001u ? 1000u : p - 1u) * ADC_FULL_SCALE) / 1000u);
}

static uint32_t sim_wind_permille(void)
{
    static uint32_t lcg = 12345u, t, gust_x1000 = 1000u;
    static int32_t w_x16;
    if (++t >= 200u) {
        t = 0u;
        lcg = lcg * 1664525u + 1013904223u;
        gust_x1000 = 300u + (lcg >> 16) % 1400u;
    }
    const int32_t goal = (int32_t)(g_sim.wind * 4u * gust_x1000 / 1000u) * 16;
    const int32_t diff = goal - w_x16;
    int32_t d = diff / 300;
    if (d == 0 && diff != 0) d = diff > 0 ? 1 : -1;
    w_x16 += d;
    return (uint32_t)(w_x16 / 16);
}

void sim_init(void) { plant_reset(0, 0); }

void sim_poll(void)
{
    const uint32_t w = sim_wind_permille();
    g_sim.wind_now = w / 4u;
    g_plant.prop_ma = (float)(SIM_PROP_MA * (1000u + w) / 1000u);
    g_plant.load_ma = (float)g_sim.load_ma;
    g_plant.locked = g_sim.lock != 0u;
}

#endif
