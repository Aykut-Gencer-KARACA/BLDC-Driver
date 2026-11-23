#ifndef ADC_H
#define ADC_H

#include <stdbool.h>
#include <stdint.h>
#include "stm32f4xx.h"
#include "board_config.h"

void adc_init(void);

void adc_start(void);

void adc_set_software_trigger(bool sw);
void adc_sw_start(void);

void adc_awd_arm(void);
void adc_awd_disarm(void);

static inline bool adc_awd_take(void)
{
    bool hit = false;
    if ((ADC1->SR & ADC_SR_AWD) && (ADC1->CR1 & ADC_CR1_AWDIE)) hit = true;
    if ((ADC2->SR & ADC_SR_AWD) && (ADC2->CR1 & ADC_CR1_AWDIE)) hit = true;
    if ((ADC3->SR & ADC_SR_AWD) && (ADC3->CR1 & ADC_CR1_AWDIE)) hit = true;
    if (hit) { ADC1->SR = ~ADC_SR_AWD; ADC2->SR = ~ADC_SR_AWD; ADC3->SR = ~ADC_SR_AWD; }
    return hit;
}

static inline bool adc_jeoc_take(void)
{
    if (!(ADC1->SR & ADC_SR_JEOC)) return false;
    ADC1->SR = ~(ADC_SR_JEOC | ADC_SR_JSTRT);
    ADC2->SR = ~(ADC_SR_JEOC | ADC_SR_JSTRT);
    ADC3->SR = ~(ADC_SR_JEOC | ADC_SR_JSTRT);
    return true;
}

uint32_t adc_vdda_mv(void);

#endif
