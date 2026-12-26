#include "adc.h"
#include "beep.h"
#include "bemf_zc.h"
#include "clock.h"
#include "command.h"
#include "commutation.h"
#include "comm_timing.h"
#include "duty_ctrl.h"
#include "fault.h"
#include "gpio.h"
#include "measure.h"
#include "motor_cfg.h"
#include "motor_sim.h"
#include "motor_sm.h"
#include "nvic.h"
#include "protect_current.h"
#include "protect_temp.h"
#include "protect_voltage.h"
#include "scope.h"
#include "speed_ctrl.h"
#include "startup_seq.h"
#include "pwm.h"
#include "throttle.h"
#include "timebase.h"
#include "watchdog.h"
#include "ui_blob.h"

#define APP_MAGIC    0x54454C4Du
#define APP_VERSION  2u
typedef struct {
    uint32_t magic, version;
    uint32_t loops, state, fault, fault_last;
    uint32_t rpm, duty_permille, current_ma, vbus_mv;
    int32_t temp_c10;
    uint32_t pot_permille, src, rpm_target, cmd_value, starts, link_losses;
    uint32_t vbus_valid, temp_cal_ok;
    uint32_t reset_cause, boot, wdg_ok, clock_status, gpio_locked;
    uint32_t crash_type, crash_pc;
    uint32_t overruns, poll_cyc_max, adc_seq;
    uint32_t catches, demag_steps, advance_deg, beep_toggles;
    uint32_t arm_flags, limit_flags;
    uint32_t reversed;
    uint32_t start_rpm, start_duty;
    uint32_t mcfg_status;
    mcfg_t mcfg;
} app_status_t;
volatile app_status_t g_app;

#define LINK_MAGIC  0x43444C42u
#define LINK_VER    1u

typedef struct {
    uint32_t magic, version;
    const volatile void *app; uint32_t app_size;
    const volatile void *cmd; uint32_t cmd_size;
    const volatile void *scope; const void *scope_buf; uint32_t scope_n;
    const volatile void *gains;
    const volatile void *sim;
    const void *ui; uint32_t ui_size;
} link_dir_t;

__attribute__((section(".bldc_dir"), used)) const link_dir_t g_link_dir = {
    LINK_MAGIC, LINK_VER,
    &g_app, sizeof g_app,
    &g_cmd, sizeof g_cmd,
    &g_scope, g_scope_buf, SCOPE_N,
    &g_spd_gains,
#ifdef MOTOR_SIM
    &g_sim,
#else
    0,
#endif
    ui_gz, sizeof ui_gz,
};

static fault_boot_t boot_of(wdg_reset_t c, bool crash)
{
    if (crash) return FAULT_BOOT_CRASH;
    if (c == WDG_RST_IWDG || c == WDG_RST_WWDG) return FAULT_BOOT_WATCHDOG;
    if (c == WDG_RST_BROWN_OUT) return FAULT_BOOT_BROWNOUT;
    return FAULT_BOOT_NORMAL;
}

int main(void)
{
    const wdg_reset_t cause = wdg_reset_cause();
    nvic_fault_record_t rec;
    const bool crash = nvic_fault_take(&rec);
    g_app.magic = APP_MAGIC; g_app.version = APP_VERSION;
    g_app.wdg_ok = wdg_init();
    g_app.reset_cause = cause;
    g_app.crash_type = crash ? rec.type : 0u; g_app.crash_pc = crash ? rec.pc : 0u;

    g_app.mcfg_status = mcfg_load((const mcfg_store_t *)MCFG_FLASH_ADDR);
    g_app.mcfg = g_mcfg;

    const clock_status_t cs = clock_init();
    g_app.clock_status = cs;
    wdg_feed();
    gpio_init();
    g_app.gpio_locked = gpio_lock_pwm_pins();
    pwm_init();
    adc_init();
    wdg_feed();
    tb_init();
#ifdef MOTOR_SIM
    sim_init();
#endif
    nvic_init();
    adc_start();
    scope_init();
    msm_init();
    fault_set_boot(boot_of(cause, crash));
    g_app.boot = fault_boot();
    if (cs != CLOCK_OK) fault_raise(FAULT_CLOCK_INIT);
    else if (!g_app.wdg_ok) fault_raise(FAULT_WDG_INIT);   // no hang protection: refuse to drive
    else if (fault_boot() == FAULT_BOOT_NORMAL) msm_beep_power_on();
    adc_awd_arm();
    wdg_feed();

    uint32_t t_next = tb_now() + 1000u;
    for (;;) {
        const uint32_t now = tb_now();
        if ((int32_t)(now - t_next) < 0) continue;
        if ((int32_t)(now - t_next) >= 1000) { g_app.overruns++; t_next = now; }
        t_next += 1000u;

        const uint32_t c0 = clock_cycles();
        meas_sample_t s;
        const bool have = measure_copy(&s);
        const msm_state_t st = msm_poll(now, have ? &s : 0);
        wdg_feed();
        const uint32_t c = clock_cycles() - c0;
        if (c > g_app.poll_cyc_max) g_app.poll_cyc_max = c;

        g_app.loops++;
        g_app.fault = fault_code(); g_app.fault_last = fault_last();
        const bool run = st == MSM_RUN;   // the bus and the current are measured only then: no stale values after a stop
        sim_view_t v = { st, msm_rpm(), dc_duty(), run ? pc_avg_ma() : 0u, run ? pv_mv() : 0u, run && pv_valid(), msm_starts() };
#ifdef MOTOR_SIM
        sim_poll();
#endif
        g_app.state = v.state; g_app.rpm = v.rpm; g_app.duty_permille = v.duty; g_app.current_ma = v.ma;
        g_app.vbus_mv = v.vbus_mv; g_app.vbus_valid = v.vbus_valid; g_app.starts = v.starts;
        g_app.temp_c10 = tmp_c10(); g_app.temp_cal_ok = tmp_cal_ok();
        g_app.pot_permille = thr_permille(); g_app.src = cmd_source();
        g_app.rpm_target = cmd_rpm_target(); g_app.cmd_value = g_cmd.value; g_app.link_losses = cmd_link_losses();
        g_app.arm_flags = cmd_arm_flags();
        g_app.limit_flags = (run && pc_cap() < 1000u ? 1u : 0u) | (run && pv_cap() < 1000u ? 2u : 0u) | (tmp_cap() < 1000u ? 4u : 0u);
        g_app.reversed = comm_reversed();
        const st_state_t ss = st_state();
        const uint32_t step_us = st_step_us();
        const bool ramp = st == MSM_STARTING && ss == ST_RAMP;
        g_app.start_rpm = ramp && step_us ? 60000000u / (6u * g_mcfg.pole_pairs * step_us) : 0u;
        g_app.start_duty = ramp || (st == MSM_STARTING && ss == ST_ALIGN) ? TIM1->CCR1 * 1000u / DUTY_TO_CCR(1000u) : 0u;
        g_app.adc_seq = have ? s.seq : 0u;
        g_app.catches = st_catches(); g_app.demag_steps = zc_demag_steps();
        g_app.advance_deg = ct_advance_deg(); g_app.beep_toggles = beep_toggles();
    }
}
