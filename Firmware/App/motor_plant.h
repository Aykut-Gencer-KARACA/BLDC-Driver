#ifndef MOTOR_PLANT_H
#define MOTOR_PLANT_H

#include <stdbool.h>
#include <stdint.h>
#include "measure.h"

// Physical model of motor + propeller + supply. Replaces the ADC: the real start-up, ZC and commutation code runs on its samples.
typedef struct {
    float theta_s, theta_c;   // sin / cos of the electrical angle
    float w;                  // mechanical rad/s, negative = reverse
    float i, vbus;            // A (into the PWM phase), V
    float i_max, vbus_max;    // peaks since plant_reset
    float acc;                // rpm/s per A: sets the inertia
    float prop_ma, load_ma;   // propeller load at SIM_PROP_REF_RPM, extra constant load
    float vsup, rsup;
    uint32_t noise;           // +- ADC counts on the phase and neutral readings
    int32_t offset;           // ADC counts added to the neutral reading: divider error
    bool locked;              // rotor held by hand
} plant_t;

extern volatile plant_t g_plant;

void plant_reset(int32_t angle_deg, int32_t rpm);   // rotor position and speed; load and supply back to defaults
void plant_advance(uint32_t now_us);                // integrates up to now, then latches the outputs: call in the ADC interrupt and on both sides of msm_on_timer
void plant_sample(meas_sample_t *s);                // everything except pot; call after plant_advance
int32_t plant_rpm(void);
uint32_t plant_step_us(void);                       // true time of 60 electrical degrees

#endif
