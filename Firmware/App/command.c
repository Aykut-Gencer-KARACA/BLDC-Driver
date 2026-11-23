#include "command.h"
#include "board_config.h"
#include "throttle.h"

volatile cmd_link_t g_cmd;

static cmd_src_t s_src;
static bool s_app_armed;
static uint32_t s_hb, s_hb_age, s_losses, s_value;

void cmd_init(void)
{
    thr_init();
    s_src = CMD_SRC_POT; s_app_armed = false;
    s_hb = g_cmd.heartbeat; s_hb_age = CMD_HB_TIMEOUT_MS; s_losses = 0u; s_value = 0u;
}

void cmd_update(int32_t pot_raw)
{
    if (pot_raw >= 0) thr_update((uint32_t)pot_raw);

    const uint32_t hb = g_cmd.heartbeat;
    if (hb != s_hb) { s_hb = hb; s_hb_age = 0u; }
    else if (s_hb_age < CMD_HB_TIMEOUT_MS) s_hb_age++;
    const uint32_t req = g_cmd.src;
    const bool live = g_cmd.magic == CMD_MAGIC && s_hb_age < CMD_HB_TIMEOUT_MS;
    const bool app_on = live && req > CMD_SRC_POT && req < CMD_SRC_COUNT;

    const cmd_src_t want = app_on ? (cmd_src_t)req : CMD_SRC_POT;
    if (want != s_src) {
        const bool lost = s_src != CMD_SRC_POT && want == CMD_SRC_POT && !app_on;
        if (lost && g_cmd.magic == CMD_MAGIC && s_hb_age >= CMD_HB_TIMEOUT_MS) s_losses++;
        s_src = want;
        s_app_armed = false;
        if (lost) thr_disarm();
    }
    s_value = (s_src == CMD_SRC_POT) ? 0u : g_cmd.value;
    if (s_src != CMD_SRC_POT && s_value == 0u) s_app_armed = thr_armed() && thr_is_zero();
    if (s_src != CMD_SRC_POT && !s_app_armed) s_value = 0u;
}

cmd_src_t cmd_source(void) { return s_src; }
bool cmd_armed(void) { return s_src == CMD_SRC_POT ? thr_armed() : s_app_armed; }
bool cmd_is_zero(void) { return s_src == CMD_SRC_POT ? thr_is_zero() : s_value == 0u; }
bool cmd_want(void) { return cmd_armed() && !cmd_is_zero(); }

uint32_t cmd_duty_permille(void)
{
    if (s_src == CMD_SRC_POT) return thr_duty_permille();
    if (s_src != CMD_SRC_DUTY || !s_app_armed || s_value == 0u) return 0u;
    if (s_value < DUTY_MIN_PERMILLE) return DUTY_MIN_PERMILLE;
    return s_value > DUTY_MAX_PERMILLE ? DUTY_MAX_PERMILLE : s_value;
}

uint32_t cmd_rpm_target(void)
{
    if (s_src != CMD_SRC_RPM || !s_app_armed) return 0u;
    return s_value > CMD_RPM_MAX ? CMD_RPM_MAX : s_value;
}

void cmd_disarm(void) { thr_disarm(); s_app_armed = false; }
uint32_t cmd_link_losses(void) { return s_losses; }
bool cmd_stop_requested(void) { return g_cmd.stop == CMD_STOP_MAGIC; }

uint32_t cmd_arm_flags(void)
{
    return (thr_is_zero() ? CMD_ARM_POT_ZERO : 0u) | (thr_armed() ? CMD_ARM_POT_ARMED : 0u) | (s_app_armed ? CMD_ARM_APP_ARMED : 0u);
}
