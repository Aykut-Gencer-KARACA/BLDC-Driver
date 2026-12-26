#include "gpio.h"
#include "stm32f4xx_ll_bus.h"
#include "stm32f4xx_ll_gpio.h"

#define PA_USED   ((1u << PWM_AH_PIN) | (1u << PWM_CH_PIN) | (1u << AIN_SHUNT_A_PIN) | (1u << AIN_BEMF_A_PIN) | \
                   (1u << AIN_SHUNT_B_PIN) | (1u << AIN_BEMF_B_PIN) | (1u << 13) | (1u << 14) | (1u << 9))
#define PB_USED   ((1u << PWM_AL_PIN) | (1u << PWM_BL_PIN) | (1u << PWM_CL_PIN))
#define PC_USED   ((1u << AIN_SHUNT_C_PIN) | (1u << AIN_BEMF_C_PIN) | (1u << AIN_NEUTRAL_PIN) | (1u << AIN_POT_PIN))
_Static_assert((UNUSED_PINS_GPIOA & PA_USED) == 0u, "bos PA listesi kullanilan/SWD pinine cakisiyor");
_Static_assert((UNUSED_PINS_GPIOB & PB_USED) == 0u, "bos PB listesi TIM1 pinine cakisiyor");
_Static_assert((UNUSED_PINS_GPIOC & PC_USED) == 0u, "bos PC listesi analog pine cakisiyor");
#if !defined(BOARD_DISCOVERY)

_Static_assert(__builtin_popcount(UNUSED_PINS_GPIOA) + __builtin_popcount(UNUSED_PINS_GPIOB) +
               __builtin_popcount(UNUSED_PINS_GPIOC) + __builtin_popcount(UNUSED_PINS_GPIOD) + 1 == 33,
               "bos pin sayisi 33 olmali");
#endif

static void pwm_pin(GPIO_TypeDef *port, uint32_t pin)
{
    const uint32_t m = 1u << pin;
    LL_GPIO_ResetOutputPin(port, m);
    LL_GPIO_SetPinOutputType(port, m, LL_GPIO_OUTPUT_PUSHPULL);
    LL_GPIO_SetPinSpeed(port, m, LL_GPIO_SPEED_FREQ_VERY_HIGH);
    LL_GPIO_SetPinPull(port, m, LL_GPIO_PULL_NO);
    if (pin < 8u) LL_GPIO_SetAFPin_0_7(port, m, PWM_GPIO_AF);
    else          LL_GPIO_SetAFPin_8_15(port, m, PWM_GPIO_AF);
#ifdef MOTOR_SIM
    LL_GPIO_SetPinMode(port, m, LL_GPIO_MODE_OUTPUT);   // virtual motor: the gates stay low even on a real ESC board
#else
    LL_GPIO_SetPinMode(port, m, LL_GPIO_MODE_ALTERNATE);
#endif
}

static void analog_pin(GPIO_TypeDef *port, uint32_t pin)
{
    LL_GPIO_SetPinPull(port, 1u << pin, LL_GPIO_PULL_NO);
    LL_GPIO_SetPinMode(port, 1u << pin, LL_GPIO_MODE_ANALOG);
}

static void analog_mask(GPIO_TypeDef *port, uint32_t mask)
{
    for (uint32_t pin = 0; pin < 16u; pin++)
        if (mask & (1u << pin)) analog_pin(port, pin);
}

void gpio_init(void)
{
    LL_AHB1_GRP1_EnableClock(LL_AHB1_GRP1_PERIPH_GPIOA | LL_AHB1_GRP1_PERIPH_GPIOB |
                             LL_AHB1_GRP1_PERIPH_GPIOC | LL_AHB1_GRP1_PERIPH_GPIOD);
#if defined(BOARD_DISCOVERY)
    LL_AHB1_GRP1_EnableClock(LL_AHB1_GRP1_PERIPH_GPIOE);
#endif
    (void)RCC->AHB1ENR;

    pwm_pin(PWM_AH_PORT, PWM_AH_PIN);
    pwm_pin(PWM_BH_PORT, PWM_BH_PIN);
    pwm_pin(PWM_CH_PORT, PWM_CH_PIN);
    pwm_pin(PWM_AL_PORT, PWM_AL_PIN);
    pwm_pin(PWM_BL_PORT, PWM_BL_PIN);
    pwm_pin(PWM_CL_PORT, PWM_CL_PIN);

    analog_pin(AIN_SHUNT_A_PORT, AIN_SHUNT_A_PIN);
    analog_pin(AIN_BEMF_A_PORT,  AIN_BEMF_A_PIN);
    analog_pin(AIN_SHUNT_B_PORT, AIN_SHUNT_B_PIN);
    analog_pin(AIN_BEMF_B_PORT,  AIN_BEMF_B_PIN);
    analog_pin(AIN_SHUNT_C_PORT, AIN_SHUNT_C_PIN);
    analog_pin(AIN_BEMF_C_PORT,  AIN_BEMF_C_PIN);
    analog_pin(AIN_NEUTRAL_PORT, AIN_NEUTRAL_PIN);
    analog_pin(AIN_POT_PORT,     AIN_POT_PIN);

    analog_mask(GPIOA, UNUSED_PINS_GPIOA);
    analog_mask(GPIOB, UNUSED_PINS_GPIOB);
    analog_mask(GPIOC, UNUSED_PINS_GPIOC);
    analog_mask(GPIOD, UNUSED_PINS_GPIOD);

    gpio_dbg_clear();
    LL_GPIO_SetPinOutputType(DBG_PIN_PORT, 1u << DBG_PIN, LL_GPIO_OUTPUT_PUSHPULL);
    LL_GPIO_SetPinSpeed(DBG_PIN_PORT, 1u << DBG_PIN, LL_GPIO_SPEED_FREQ_HIGH);
    LL_GPIO_SetPinPull(DBG_PIN_PORT, 1u << DBG_PIN, LL_GPIO_PULL_NO);
    LL_GPIO_SetPinMode(DBG_PIN_PORT, 1u << DBG_PIN, LL_GPIO_MODE_OUTPUT);
}

static bool lock_port(GPIO_TypeDef *port, uint32_t mask)
{
    LL_GPIO_LockPin(port, mask);
    return LL_GPIO_IsAnyPinLocked(port) && ((port->LCKR & mask) == mask);
}

bool gpio_lock_pwm_pins(void)
{
    bool ok = true;

#if defined(BOARD_DISCOVERY)
    ok &= lock_port(GPIOA, (1u << PWM_AH_PIN) | (1u << PWM_CH_PIN));
    ok &= lock_port(GPIOE, 1u << PWM_BH_PIN);
#else
    _Static_assert(PWM_AH_PIN == 8u && PWM_BH_PIN == 9u && PWM_CH_PIN == 10u, "ust kollar PA8-10");
    ok &= lock_port(GPIOA, (1u << PWM_AH_PIN) | (1u << PWM_BH_PIN) | (1u << PWM_CH_PIN));
#endif
    ok &= lock_port(GPIOB, (1u << PWM_AL_PIN) | (1u << PWM_BL_PIN) | (1u << PWM_CL_PIN));
    return ok;
}
