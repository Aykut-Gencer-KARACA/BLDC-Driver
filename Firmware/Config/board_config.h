#ifndef BOARD_CONFIG_H
#define BOARD_CONFIG_H

#include <stdint.h>

#if defined(BOARD_DISCOVERY) && defined(BOARD_ESC)
#error "BOARD_DISCOVERY ve BOARD_ESC ayni anda tanimli olamaz"
#endif
#if !defined(BOARD_DISCOVERY) && !defined(BOARD_ESC)
#define BOARD_ESC 1
#endif

#define HSE_HZ                  8000000u
#define PLL_M                   4u
#define PLL_N                   168u
#define PLL_P                   2u
#define PLL_Q                   7u
#define SYSCLK_HZ               (HSE_HZ / PLL_M * PLL_N / PLL_P)
#define HCLK_HZ                 SYSCLK_HZ
#define APB1_DIV                4u
#define APB2_DIV                2u
#define PCLK1_HZ                (HCLK_HZ / APB1_DIV)
#define PCLK2_HZ                (HCLK_HZ / APB2_DIV)
#define TIM_APB1_CLK_HZ         (PCLK1_HZ * 2u)
#define TIM_APB2_CLK_HZ         (PCLK2_HZ * 2u)
#define FLASH_WAIT_STATES       5u

#define PWM_AH_PORT             GPIOA
#define PWM_AH_PIN              8u
#if defined(BOARD_DISCOVERY)
#define PWM_BH_PORT             GPIOE
#define PWM_BH_PIN              11u
#else
#define PWM_BH_PORT             GPIOA
#define PWM_BH_PIN              9u
#endif
#define PWM_CH_PORT             GPIOA
#define PWM_CH_PIN              10u
#define PWM_AL_PORT             GPIOB
#define PWM_AL_PIN              13u
#define PWM_BL_PORT             GPIOB
#define PWM_BL_PIN              14u
#define PWM_CL_PORT             GPIOB
#define PWM_CL_PIN              15u
#define PWM_GPIO_AF             1u

#define AIN_SHUNT_A_PORT        GPIOA
#define AIN_SHUNT_A_PIN         0u
#define AIN_SHUNT_A_CH          0u
#define AIN_BEMF_A_PORT         GPIOA
#define AIN_BEMF_A_PIN          1u
#define AIN_BEMF_A_CH           1u
#define AIN_SHUNT_B_PORT        GPIOA
#define AIN_SHUNT_B_PIN         2u
#define AIN_SHUNT_B_CH          2u
#define AIN_BEMF_B_PORT         GPIOA
#define AIN_BEMF_B_PIN          3u
#define AIN_BEMF_B_CH           3u
#define AIN_SHUNT_C_PORT        GPIOC
#define AIN_SHUNT_C_PIN         0u
#define AIN_SHUNT_C_CH          10u
#define AIN_BEMF_C_PORT         GPIOC
#define AIN_BEMF_C_PIN          1u
#define AIN_BEMF_C_CH           11u
#define AIN_NEUTRAL_PORT        GPIOC
#define AIN_NEUTRAL_PIN         2u
#define AIN_NEUTRAL_CH          12u
#define AIN_POT_PORT            GPIOC
#define AIN_POT_PIN             3u
#define AIN_POT_CH              13u
#if defined(BOARD_DISCOVERY)
#define POT_INVERTED            0
#else
#define POT_INVERTED            1
#endif

#if defined(BOARD_DISCOVERY)
#define UNUSED_PINS_GPIOA       0x0000u
#define UNUSED_PINS_GPIOB       0x0000u
#define UNUSED_PINS_GPIOC       0x0000u
#define UNUSED_PINS_GPIOD       0x0000u
#else

#define UNUSED_PINS_GPIOA       ((1u<<4)|(1u<<5)|(1u<<6)|(1u<<7)|(1u<<11)|(1u<<12)|(1u<<15))

#define UNUSED_PINS_GPIOB       0x0FFFu

#define UNUSED_PINS_GPIOC       0xFFF0u

#define UNUSED_PINS_GPIOD       (1u<<2)
#endif

#if defined(BOARD_DISCOVERY)
#define DBG_PIN_PORT            GPIOD
#define DBG_PIN                 13u
#else
#define DBG_PIN_PORT            GPIOB
#define DBG_PIN                 12u
#endif

#define PWM_FREQ_HZ             30000u
#define PWM_ARR                 (TIM_APB2_CLK_HZ / (2u * PWM_FREQ_HZ))
#define PWM_DTG                 0x94u
#define PWM_DEADTIME_NS         1000u
#define PWM_DEADTIME_TICKS      (PWM_DEADTIME_NS * (TIM_APB2_CLK_HZ / 1000000u) / 1000u)
#define PWM_CCR4_ADC_TRIG       ((ADC_INJ_LATENCY_CYCLES + ADC_SAMPLE_CYCLES + ADC_CONV_CYCLES / 2u) * TIM_TICKS_PER_ADC_CYCLE - PWM_DEADTIME_TICKS / 2u)
#define PWM_CCR4_VBUS_TRIG      4u     /* phase sampled around the centre of the pulse: Vbus from DUTY_MIN_OFF_PERMILLE up */
#define PWM_CCR4_OFF_TRIG       (PWM_ARR - 100u)   /* just after the centre of the off time: both driven phases sit at ground */
#define SENSE_VBUS_EVERY        16u    /* off-time sensing: one sample in 16 still reads Vbus */
#define SENSE_OFF_LEAVE_PERMILLE 220u
#define SENSE_OFF_STEP_US       450u   /* off-time sensing only below this speed */
#define DUTY_SCALE              1000u
#define DUTY_MAX_PERMILLE       850u
#define DUTY_MIN_PERMILLE       150u   /* >= MEAS_VBUS_MIN_CCR: Vbus stays measured at every running duty */
#define DUTY_MIN_OFF_PERMILLE   60u    /* lowest duty a motor setting may ask for: below DUTY_MIN_PERMILLE only with off-time sensing */
#define DUTY_TO_CCR(p)          ((uint32_t)(p) * PWM_ARR / DUTY_SCALE)
#define DUTY_RAMP_DOWN_PER_MS   4u
#define DUTY_RAMP_DOWN_REGEN_PER_MS 1u
#define DUTY_RAMP_DOWN_LOW_MS   4u     /* below DUTY_MIN_PERMILLE: ms per permille; the lower the duty, the higher a coasting motor boosts Vbus */
#define DUTY_RAMP_UP_PER_MS     2u
#define PRECHARGE_MS            2u

#define ADC_PRESCALER           4u
#define ADC_CLK_HZ              (PCLK2_HZ / ADC_PRESCALER)
#define ADC_SAMPLE_CYCLES       15u
#define ADC_CONV_CYCLES         (ADC_SAMPLE_CYCLES + 12u)
#define ADC_INJ_LATENCY_CYCLES  3u
#define TIM_TICKS_PER_ADC_CYCLE (TIM_APB2_CLK_HZ / ADC_CLK_HZ)
#define ADC_R1_END_TICKS        ((ADC_INJ_LATENCY_CYCLES + ADC_SAMPLE_CYCLES) * TIM_TICKS_PER_ADC_CYCLE)
#define ADC_R2_END_TICKS        (ADC_R1_END_TICKS + ADC_CONV_CYCLES * TIM_TICKS_PER_ADC_CYCLE)
#define ADC_EDGE_MARGIN_TICKS   40u
#define ADC_FULL_SCALE          4095u
#define ADC_VREF_MV             3300u

#define ADC1_RANK1_CH           AIN_BEMF_A_CH
#define ADC1_RANK2_CH           AIN_NEUTRAL_CH
#define ADC1_RANK3_CH           AIN_SHUNT_A_CH
#define ADC2_RANK1_CH           AIN_BEMF_B_CH
#define ADC2_RANK2_CH           AIN_POT_CH
#define ADC2_RANK3_CH           AIN_SHUNT_B_CH
#define ADC3_RANK1_CH           AIN_BEMF_C_CH
#define ADC3_RANK2_CH           AIN_SHUNT_C_CH
#define ADC3_RANK3_CH           AIN_SHUNT_C_CH

#define I_MA_PER_LSB_NUM        403u
#define I_MA_PER_LSB_DEN        100u
#define VPH_MV_PER_LSB_NUM      4035u
#define VPH_MV_PER_LSB_DEN      1000u
#define VN_MV_PER_LSB_NUM       4062u
#define VN_MV_PER_LSB_DEN       1000u
#define NEUTRAL_CORR_NUM        10066u
#define NEUTRAL_CORR_DEN        10000u

#define I_TRIP_A                12u
#define I_TRIP_COUNTS           2978u
#define I_TRIP_CONFIRM_US       40u   /* > one PWM period, so two injected-only samples can still confirm */
#define I_TRIP_CONFIRM_CYC      (I_TRIP_CONFIRM_US * (SYSCLK_HZ / 1000000u))
#define I_CONT_LIMIT_A          10u
#define I_CONT_LIMIT_COUNTS     2482u
#define I_CONT_AVG_MS           5u
#define VBUS_LOW_MV             9900u
#define VBUS_CUTOFF_MV          9000u
#define VBUS_HIGH_MV            13500u
#define VBUS_LOW_COUNTS         2453u
#define VBUS_HIGH_COUNTS        3346u

#define VBUS_MV_TO_COUNTS(mv)   (((uint32_t)(mv) * VPH_MV_PER_LSB_DEN + VPH_MV_PER_LSB_NUM / 2u) / VPH_MV_PER_LSB_NUM)
#define VBUS_LOW_REL_MV         10200u
#define VBUS_HIGH_REL_MV        13200u
#define VBUS_OV_STOP_MV         14200u
#define VBUS_UV_FILT_SHIFT      4u
#define VBUS_CUTOFF_MS          500u
#define VBUS_OV_STOP_MS         2u
#define VBUS_HOLD_MAX_MS        200u
#define VBUS_REGEN_RISE_MV      300u
#define VBUS_REGEN_REL_MV       150u
#define VBUS_BASE_FILT_SHIFT    8u
#define VBUS_STALE_MS           20u

#define TEMP_LIMIT_C            80
#define TEMP_STOP_C             95
#define TEMP_REARM_C            70

#define SPD_KP_MILLI            25
#define SPD_KI_MICRO            333
#define SPD_TRACK_PERMILLE      50
#define SPD_RPM_FILT_SHIFT      3u

#define BEEP_ENABLE             1
#define BEEP_DUTY_PERMILLE      60u

#if defined(BOARD_DISCOVERY)
#define AWD_ADC_MASK            0x1u
#else
#define AWD_ADC_MASK            0x7u
#endif

#define MOTOR_POLE_PAIRS        7u      /* the motor defaults: motor_cfg.c, the PC app can store others */
#define MOTOR_KV                1000u
#define SIM_KV_RPM_PER_V        1250u
#define SIM_R_MOHM              480u
#define SIM_I0_MA               400u
#define SIM_PROP_REF_RPM        3300u
#define SIM_PROP_MA             3000u
#define SIM_ACC_RPM_PER_AS      3500u   /* fitted to the 2026-12-15 propeller start (10 ms, 0.995, 13 %: closed loop at 750-890 rpm) */
#define SIM_VSUP_MV             12300u
#define SIM_RSUP_MOHM           200u
#define SIM_L_NH                30000.0f   /* line to line, typical for an A2212: not measured */
#define SIM_CBUS_UF             300.0f
#define ALIGN_MS                600u
#define ALIGN_DUTY_PERMILLE     70u
#define ALIGN_RAMP_PERCENT      20u
#define RAMP_STEP_START_US      10000u
#define RAMP_STEP_END_US        1000u
#define RAMP_DUTY_PERMILLE      130u     /* 150 drew 11 A on the A2212: tripped before the closed loop */
#define ZC_GOOD_TO_CLOSE_LOOP   12u
#define RAMP_CLOSE_STEP_US      2000u
#define RAMP_SOFT_STEPS         40u
#define STARTUP_MAX_RETRIES     3u
#define SPIN_CHECK_MS           20u
#define RAMP_DECAY_PERMILLE     995u
#define RAMP_HOLD_STEPS         36u
#define RETRY_PAUSE_MS          300u
#define BLANKING_PERCENT        25u
#define BLANKING_MIN_PWM        1u
#define ZC_CONFIRM_SAMPLES      2u
#define ZC_LAG_COMP_US          3u
#define TIMING_ADVANCE_DEG      20u     /* default of the motor setting, above ADV_HIGH_STEP_US speed */
#define ADV_MAX_DEG             25u
#define ADV_LOW_DEG             5u
#define ADV_LOW_STEP_US         317u
#define ADV_HIGH_STEP_US        143u
#define DEMAG_RAIL_DIV          16u
#define ZC_MISS_MAX             6u
#define ZC_MIN_BEMF_COUNTS      20u     /* 80 mV past the reference at the end of a step; a stopped rotor only gives noise */
#define ZC_BEFORE_BEMF_COUNTS   100u    /* 400 mV before a found crossing also proves a turning rotor: at 5-6 samples a step the last one can sit on the crossing */
#define ZC_OFF_REF_COUNTS       10u     /* off time: the crossing is at 0 V and the ADC cannot see below it */
#define ZC_OFF_BLANK_US         250u    /* off time: covers the freewheel at low duty (80 us at 3 A), leaves the falling phase time to show its back-EMF */
#define ZC_OFF_MIN_COUNTS       12u     /* off time: 48 mV above that reference proves a turning rotor */
#define ZC_COAST_MAX            3u      /* lost crossings in a row bridged on the predicted time */
#define ZC_COAST_GOOD           12u     /* good crossings before the prediction is trusted */
#define ZC_WEAK_MAX             12u     /* steps in a row below it: the rotor is not turning with us */
#define ZC_TIMEOUT_PERCENT      200u
#define ZC_MISS_SLOWDOWN_PERCENT 125u
#define STEP_US_MIN             80u
#define STEP_US_MAX             20000u
#define CATCH_SPIN_ENABLE       1
#define CATCH_MS                150u
#define CATCH_GOOD_STEPS        6u
#define CATCH_STEP_US_MAX       (2u * RAMP_STEP_END_US)
#define CATCH_MARGIN_COUNTS     20u
#define CATCH_VBUS_DEFAULT_MV   12000u
#define MOTOR_SPIN_BEMF_MV      300u
#define ZC_METHOD_NEUTRAL       0
#define ZC_METHOD_HALF_BUS      1
#ifndef ZC_METHOD
#define ZC_METHOD               ZC_METHOD_NEUTRAL
#endif

#define THROTTLE_DEADBAND_PERMILLE 30u
#define ARM_ZERO_HOLD_MS        500u

#define TIM2_TICK_HZ            1000000u
#define TIM2_PSC                (TIM_APB1_CLK_HZ / TIM2_TICK_HZ - 1u)

#define MCFG_FLASH_ADDR         0x080E0000u   /* sector 11, left out of the linker script */

#define LSI_HZ                  32000u
#define IWDG_TIMEOUT_MIN_MS     13u
#define IWDG_PRESCALER_DIV      4u
#define IWDG_RELOAD             160u
#define IWDG_TIMEOUT_MS         (IWDG_RELOAD * IWDG_PRESCALER_DIV * 1000u / LSI_HZ)

#define IRQ_PRIO_ADC            0u
#define IRQ_PRIO_TIM2           1u

_Static_assert(SYSCLK_HZ == 168000000u, "SYSCLK 168 MHz olmali");
_Static_assert(HSE_HZ / PLL_M == 2000000u, "VCO girisi 2 MHz olmali");
_Static_assert(HSE_HZ / PLL_M * PLL_N / PLL_Q == 48000000u, "USB saati 48 MHz");
_Static_assert(PCLK1_HZ <= 42000000u && PCLK2_HZ <= 84000000u, "APB sinirlari");
_Static_assert(APB1_DIV > 1u && APB2_DIV > 1u, "timer saati x2 kurali yalniz APB bolucu > 1 iken gecerli");
#ifdef HSE_VALUE
_Static_assert(HSE_VALUE == HSE_HZ, "Makefile HSE_VALUE ile board_config HSE_HZ ayni olmali (LL/CMSIS HSE_VALUE kullanir)");
#endif
_Static_assert(PWM_ARR == 2800u, "ARR 2800 olmali (30 kHz)");
_Static_assert(ADC_CLK_HZ == 21000000u && ADC_CLK_HZ <= 36000000u, "ADC saati 21 MHz");
_Static_assert(3u * ADC_CONV_CYCLES * 1000000u / ADC_CLK_HZ < 1000000u / PWM_FREQ_HZ, "3 sira bir PWM turuna sigmali");
_Static_assert(TIM2_PSC == 83u, "TIM2 1 MHz");
_Static_assert(IWDG_TIMEOUT_MS == 20u, "IWDG 20 ms");
_Static_assert(DUTY_TO_CCR(DUTY_MAX_PERMILLE) == 2380u, "duty %85 = CCR 2380");
_Static_assert(TIM_TICKS_PER_ADC_CYCLE == 8u && PWM_DEADTIME_TICKS == 168u, "zamanlama birimleri");
_Static_assert(PWM_CCR4_ADC_TRIG >= 1u && PWM_CCR4_ADC_TRIG < PWM_ARR, "ADC tetigi sayac araliginda olmali");
_Static_assert(DUTY_TO_CCR(DUTY_MIN_PERMILLE) >= ADC_R2_END_TICKS - PWM_CCR4_ADC_TRIG + ADC_EDGE_MARGIN_TICKS,
               "notr okumasi en dusuk duty de acik darbe bitmeden yapilmali");
_Static_assert(DUTY_TO_CCR(DUTY_MIN_PERMILLE) + ADC_R1_END_TICKS >= PWM_CCR4_ADC_TRIG + PWM_DEADTIME_TICKS + ADC_EDGE_MARGIN_TICKS,
               "faz okumasi en dusuk duty de ust MOSFET acildiktan sonra yapilmali");

_Static_assert(DUTY_TO_CCR(DUTY_MIN_OFF_PERMILLE) + PWM_CCR4_VBUS_TRIG >= ADC_R1_END_TICKS + 24u,
               "bara okumasi acik darbe bitmeden bitmeli");
_Static_assert(DUTY_TO_CCR(SENSE_OFF_LEAVE_PERMILLE) + PWM_DEADTIME_TICKS + ADC_EDGE_MARGIN_TICKS < PWM_CCR4_OFF_TRIG - ADC_R1_END_TICKS,
               "kapali anda ornek, sonraki darbeden once bitmeli");

_Static_assert((DUTY_SCALE - DUTY_MAX_PERMILLE) * (1000000000u / PWM_FREQ_HZ) / DUTY_SCALE >= 4950u,
               "duty ust siniri bootstrap icin cok yuksek");

#define WITHIN_1PCT(x, target)  ((x) * 100u >= (target) * 99u && (x) * 100u <= (target) * 101u)
_Static_assert(WITHIN_1PCT(I_TRIP_COUNTS * I_MA_PER_LSB_NUM / I_MA_PER_LSB_DEN, I_TRIP_A * 1000u), "12 A esigi");
_Static_assert(WITHIN_1PCT(I_CONT_LIMIT_COUNTS * I_MA_PER_LSB_NUM / I_MA_PER_LSB_DEN, I_CONT_LIMIT_A * 1000u), "10 A esigi");
_Static_assert(WITHIN_1PCT(VBUS_LOW_COUNTS * VPH_MV_PER_LSB_NUM / VPH_MV_PER_LSB_DEN, VBUS_LOW_MV), "9,9 V esigi");
_Static_assert(WITHIN_1PCT(VBUS_HIGH_COUNTS * VPH_MV_PER_LSB_NUM / VPH_MV_PER_LSB_DEN, VBUS_HIGH_MV), "13,5 V esigi");
#if !defined(BOARD_DISCOVERY)
_Static_assert((UNUSED_PINS_GPIOB & (1u << DBG_PIN)) == 0u, "debug pini (PB12) bos pin listesinde olamaz");
#endif
_Static_assert(I_TRIP_COUNTS <= ADC_FULL_SCALE && VBUS_HIGH_COUNTS <= ADC_FULL_SCALE, "ADC araligi");

#endif
