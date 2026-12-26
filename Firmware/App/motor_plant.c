#include "motor_plant.h"
#include <math.h>
#include "commutation.h"
#include "irq_lock.h"
#include "motor_sm.h"
#include "pwm.h"
#include "startup_seq.h"
#include "timebase.h"

#define PI_F      3.14159265f
#define PP        ((float)MOTOR_POLE_PAIRS)
#define R_LL      ((float)SIM_R_MOHM / 1000.0f)
#define K_LL      (60.0f / (2.0f * PI_F * (float)SIM_KV_RPM_PER_V))   // V/(rad/s) = Nm/A, mean over a 60 deg step
#define K_PH      (K_LL / 0.955f / 1.7320508f)                        // phase peak
#define L_LL      (SIM_L_NH * 1e-9f)
#define C_BUS     (SIM_CBUS_UF * 1e-6f)
#define R_FET     0.02f
#define I_COG_A   0.2f                                                // cogging torque as current, 12N14P: 12 periods per electrical turn
#define ADC_LAG_US 4u                                                 // sampling instant to the time stamp in measure_update

typedef enum { PL_OFF, PL_BRAKE, PL_DRIVE } pl_mode_t;

volatile plant_t g_plant;
static uint32_t s_t, s_seq, s_rng = 1u, s_step;
static float s_dem_us;
static bool s_dem_high;
static pl_mode_t s_mode;

void plant_reset(int32_t angle_deg, int32_t rpm)
{
    const float a = (float)angle_deg * PI_F / 180.0f;
    const uint32_t pm = irq_lock();
    g_plant.theta_s = sinf(a); g_plant.theta_c = cosf(a);
    g_plant.w = (float)rpm * PI_F / 30.0f;
    g_plant.i = 0.0f; g_plant.i_max = 0.0f;
    g_plant.vsup = (float)SIM_VSUP_MV / 1000.0f; g_plant.rsup = (float)SIM_RSUP_MOHM / 1000.0f;
    g_plant.vbus = g_plant.vsup; g_plant.vbus_max = g_plant.vsup;
    g_plant.acc = (float)SIM_ACC_RPM_PER_AS; g_plant.prop_ma = (float)SIM_PROP_MA; g_plant.load_ma = 0.0f;
    g_plant.noise = 4u; g_plant.offset = 0; g_plant.locked = false;
    s_t = tb_now(); s_dem_us = 0.0f; s_mode = PL_OFF;
    irq_unlock(pm);
}

static pl_mode_t mode(void)
{
    if (!pwm_outputs_enabled()) return PL_OFF;
    const msm_state_t m = msm_state();
    if (m == MSM_RUN) return PL_DRIVE;
    if (m != MSM_STARTING) return PL_OFF;
    const st_state_t s = st_state();
    if (s == ST_PRECHARGE) return PL_BRAKE;
    return (s == ST_ALIGN || s == ST_RAMP || s == ST_DONE) ? PL_DRIVE : PL_OFF;
}

static float shape(uint32_t ph, float s, float c)
{
    return ph == PHASE_A ? s : ph == PHASE_B ? -0.5f * s - 0.8660254f * c : -0.5f * s + 0.8660254f * c;
}

// Integrates the interval that just ended with the outputs that were on during it.
static void integrate(float dt)
{
    volatile plant_t *p = &g_plant;
    const float s = p->theta_s, c = p->theta_c, w = p->w;
    const float duty = s_mode == PL_DRIVE ? (float)TIM1->CCR1 / (float)PWM_ARR : 0.0f;
    float tq = 0.0f, i = 0.0f;   // torque in Nm

    if (s_mode == PL_DRIVE) {
        const comm_step_t *st = comm_step(s_step);
        const float k = K_PH * (shape(st->pwm, s, c) - shape(st->low, s, c));
        const float x = dt * R_LL / L_LL;
        i = p->i + ((duty * p->vbus - k * w) / R_LL - p->i) * (x / (1.0f + 0.5f * x) < 1.0f ? x / (1.0f + 0.5f * x) : 1.0f);
        tq = k * i;
    } else if (s_mode == PL_BRAKE) tq = -3.0f * K_PH * K_PH * w / R_LL;
    p->i = i;
    if (fabsf(i) > p->i_max) p->i_max = fabsf(i);

    float v = p->vbus;
    const float in = v < p->vsup ? (p->vsup - v) / p->rsup : 0.0f;   // the supply cannot sink current
    v += (in - duty * i - 0.02f) * dt / C_BUS;
    if (v < 0.0f) v = 0.0f;
    p->vbus = v;
    if (v > p->vbus_max) p->vbus_max = v;

    if (p->locked) { p->w = 0.0f; return; }
    const float acc = p->acc * (PI_F / 30.0f);                       // rad/s^2 per A
    const float aw = fabsf(w);
    if (aw < 300.0f) {
        const float s3 = s * (3.0f - 4.0f * s * s), c3 = c * (4.0f * c * c - 3.0f);
        const float s6 = 2.0f * s3 * c3, c6 = 1.0f - 2.0f * s3 * s3;
        tq += I_COG_A * K_LL * 2.0f * s6 * c6;
    }
    float nw = w + tq / K_LL * acc * dt;
    const float q = aw * 30.0f / PI_F / (float)SIM_PROP_REF_RPM;
    const float f = ((float)SIM_I0_MA + p->load_ma + p->prop_ma * q * q) / 1000.0f * acc * dt;   // friction and drag only ever stop it
    nw = nw > f ? nw - f : nw < -f ? nw + f : 0.0f;
    p->w = nw;

    const float d = nw * PP * dt, d2 = d * d;
    const float sd = d * (1.0f - d2 / 6.0f), cd = 1.0f - d2 / 2.0f + d2 * d2 / 24.0f;
    const float ns = s * cd + c * sd, nc = c * cd - s * sd;
    const float g = 1.5f - 0.5f * (ns * ns + nc * nc);
    p->theta_s = ns * g; p->theta_c = nc * g;
}

void plant_advance(uint32_t now)
{
    const uint32_t pm = irq_lock();
    const uint32_t us = now - s_t;
    if (us && us < 0x80000000u) {
        s_t = now;
        // shortcut: gaps over 1 ms (interrupts off in a test, debugger) are skipped, integrate them if a test needs it
        if (us <= 1000u) for (uint32_t left = us; left; ) { const uint32_t h = left > 40u ? 40u : left; integrate((float)h * 1e-6f); left -= h; }
        s_dem_us = s_dem_us > (float)us ? s_dem_us - (float)us : 0.0f;
    }
    const pl_mode_t m = mode();
    const uint32_t k = comm_current();
    if (m == PL_DRIVE && s_mode == PL_DRIVE && k != s_step) {        // the phase just released freewheels through a diode
        s_dem_high = comm_step(s_step)->low == comm_step(k)->flt;
        if (g_plant.i < 0.0f) s_dem_high = !s_dem_high;
        const float d = (float)TIM1->CCR1 / (float)PWM_ARR;
        // shortcut: the slow decay at low duty is modelled only below DUTY_MIN_PERMILLE, use it everywhere when the on-time tests are re-tuned
        const float vd = d >= (float)DUTY_MIN_PERMILLE / 1000.0f ? g_plant.vbus : s_dem_high ? g_plant.vbus * (1.0f - 0.5f * d) : 0.5f * d * g_plant.vbus + 0.7f;
        s_dem_us = g_plant.vbus > 1.0f ? L_LL * 1e6f * fabsf(g_plant.i) / vd : 0.0f;
    }
    s_mode = m; s_step = k;
    irq_unlock(pm);
}

static float noise(void)
{
    s_rng ^= s_rng << 13; s_rng ^= s_rng >> 17; s_rng ^= s_rng << 5;
    const uint32_t n = g_plant.noise;
    return n ? (float)((int32_t)(s_rng % (2u * n + 1u)) - (int32_t)n) : 0.0f;
}

static uint16_t counts(float x)
{
    return x <= 0.0f ? 0u : x >= (float)ADC_FULL_SCALE ? (uint16_t)ADC_FULL_SCALE : (uint16_t)(x + 0.5f);
}

void plant_sample(meas_sample_t *o)
{
    const volatile plant_t *p = &g_plant;
    const float cpv = 1000.0f * (float)VPH_MV_PER_LSB_DEN / (float)VPH_MV_PER_LSB_NUM;
    float e[PHASE_COUNT], v[PHASE_COUNT];
    for (uint32_t k = 0; k < PHASE_COUNT; k++) { e[k] = K_PH * p->w * shape(k, p->theta_s, p->theta_c); o->shunt[k] = 0u; }

    if (s_mode == PL_DRIVE) {
        const comm_step_t *st = comm_step(s_step);
        v[st->pwm] = (o->trig == PWM_TRIG_OFF ? 0.0f : p->vbus) - p->i * R_FET;
        v[st->low] = p->i * R_FET;
        float f = 0.5f * (v[st->pwm] + v[st->low] - e[st->pwm] - e[st->low]) + e[st->flt];
        if (s_dem_us > 0.0f) f = s_dem_high ? p->vbus : 0.0f;
        v[st->flt] = f < 0.0f ? 0.0f : f > p->vbus ? p->vbus : f;
        o->shunt[st->low] = counts(p->i * 1000.0f * (float)I_MA_PER_LSB_DEN / (float)I_MA_PER_LSB_NUM);
    } else {
        const float mn = fminf(e[0], fminf(e[1], e[2]));
        for (uint32_t k = 0; k < PHASE_COUNT; k++) v[k] = s_mode == PL_BRAKE ? 0.0f : e[k] - mn;
    }
    for (uint32_t k = 0; k < PHASE_COUNT; k++) o->bemf[k] = counts(v[k] * cpv + noise());
    o->neutral = counts((v[0] + v[1] + v[2]) / 3.0f * cpv * (float)NEUTRAL_CORR_DEN / (float)NEUTRAL_CORR_NUM + noise() + (float)g_plant.offset);
    o->neutral_ph = (uint16_t)meas_neutral_to_phase(o->neutral);
    o->seq = ++s_seq;
    o->t_us = s_t + ADC_LAG_US;
}

int32_t plant_rpm(void) { return (int32_t)(g_plant.w * 30.0f / PI_F); }

uint32_t plant_step_us(void)
{
    const float a = fabsf(g_plant.w) * PP;
    return a < 1.0f ? 0xFFFFFFFFu : (uint32_t)(PI_F / 3.0f * 1e6f / a);
}
