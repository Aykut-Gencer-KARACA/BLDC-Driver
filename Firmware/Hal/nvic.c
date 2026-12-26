#include "nvic.h"
#include <stddef.h>
#include "clock.h"
#include "pwm.h"

#define FAULT_MAGIC 0xFA017EC0u

_Static_assert(TIM1_BASE + offsetof(TIM_TypeDef, BDTR) == 0x40010044u && TIM_BDTR_MOE == 0x8000u, "trampolin TIM1->BDTR adresi");

_Static_assert(__NVIC_PRIO_BITS == 4u, "STM32F4: 4 oncelik biti");
_Static_assert(IRQ_PRIO_ADC < IRQ_PRIO_TIM2 && IRQ_PRIO_TIM2 < 16u, "oncelik sirasi");

__attribute__((section(".noinit"))) static volatile nvic_fault_record_t s_fault;

void nvic_init(void)
{
    NVIC_SetPriorityGrouping(3u);
    NVIC_SetPriority(ADC_IRQn, IRQ_PRIO_ADC);
    NVIC_SetPriority(TIM2_IRQn, IRQ_PRIO_TIM2);

    SCB->CCR |= SCB_CCR_DIV_0_TRP_Msk;
    __DSB();
    NVIC_ClearPendingIRQ(ADC_IRQn);
    NVIC_ClearPendingIRQ(TIM2_IRQn);
    NVIC_EnableIRQ(ADC_IRQn);
    NVIC_EnableIRQ(TIM2_IRQn);
}

bool nvic_fault_take(nvic_fault_record_t *out)
{
    if (s_fault.magic != FAULT_MAGIC) return false;
    out->magic = s_fault.magic; out->type = s_fault.type; out->ipsr = s_fault.ipsr;
    out->cfsr = s_fault.cfsr; out->hfsr = s_fault.hfsr; out->mmfar = s_fault.mmfar; out->bfar = s_fault.bfar;
    out->pc = s_fault.pc; out->lr = s_fault.lr; out->psr = s_fault.psr;
    s_fault.magic = 0u;
    return true;
}

__attribute__((used, noreturn)) void nvic_fault_entry(const uint32_t *sp, uint32_t type)
{
    pwm_kill();
    s_fault.type = type;
    s_fault.ipsr = __get_IPSR();
    s_fault.cfsr = SCB->CFSR; s_fault.hfsr = SCB->HFSR;
    s_fault.mmfar = SCB->MMFAR; s_fault.bfar = SCB->BFAR;
    const bool sp_ok = sp != 0 && (((uint32_t)sp >= 0x20000000u && (uint32_t)sp < 0x20020000u - 32u) ||
                                   ((uint32_t)sp >= 0x10000000u && (uint32_t)sp < 0x10010000u - 32u));
    s_fault.lr = sp_ok ? sp[5] : 0u;
    s_fault.pc = sp_ok ? sp[6] : 0u;
    s_fault.psr = sp_ok ? sp[7] : 0u;
    s_fault.magic = FAULT_MAGIC;
    __DSB();
    for (;;) { }
}

#define FAULT_TRAMPOLINE(name, type_val)                       \
    __attribute__((naked)) void name(void)                     \
    {                                                          \
        __asm volatile("movw r2, #0x0044 \n" /* TIM1->BDTR */  \
                       "movt r2, #0x4001 \n"                   \
                       "ldr r3, [r2]    \n"                    \
                       "bic r3, r3, #0x8000\n" /* MOE=0, no stack */ \
                       "str r3, [r2]    \n"                    \
                       "tst lr, #4      \n"                    \
                       "ite eq          \n"                    \
                       "mrseq r0, msp   \n"                    \
                       "mrsne r0, psp   \n"                    \
                       "movs r1, %0     \n"                    \
                       "b nvic_fault_entry\n" ::"i"(type_val)); \
    }

FAULT_TRAMPOLINE(HardFault_Handler, NVIC_FAULT_HARD)
FAULT_TRAMPOLINE(MemManage_Handler, NVIC_FAULT_HARD)
FAULT_TRAMPOLINE(BusFault_Handler, NVIC_FAULT_HARD)
FAULT_TRAMPOLINE(UsageFault_Handler, NVIC_FAULT_HARD)
FAULT_TRAMPOLINE(nvic_default_handler, NVIC_FAULT_UNEXPECTED)

void NMI_Handler(void)
{
    pwm_kill();
    if (!clock_css_nmi()) {
        s_fault.type = NVIC_FAULT_NMI_OTHER;
        s_fault.ipsr = __get_IPSR();
        s_fault.cfsr = 0u; s_fault.hfsr = 0u; s_fault.mmfar = 0u; s_fault.bfar = 0u;
        s_fault.pc = 0u; s_fault.lr = 0u; s_fault.psr = 0u;
        s_fault.magic = FAULT_MAGIC;
    }
}
