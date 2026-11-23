#ifndef BEEP_H
#define BEEP_H

#include <stdbool.h>
#include <stdint.h>

typedef enum { BEEP_POWER_ON = 0, BEEP_ARMED, BEEP_TUNE_COUNT } beep_tune_t;

void beep_init(void);
void beep_play(beep_tune_t t);
void beep_stop(void);
bool beep_active(void);
void beep_poll(void);
void beep_isr(void);
uint32_t beep_toggles(void);

#endif
