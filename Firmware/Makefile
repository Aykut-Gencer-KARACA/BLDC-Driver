TARGET   := bldc_esc
PREFIX   ?= arm-none-eabi-
CC       := $(PREFIX)gcc
AS       := $(PREFIX)gcc -x assembler-with-cpp
OBJCOPY  := $(PREFIX)objcopy
SIZE     := $(PREFIX)size

SRC_DIRS  := App Motor Safety Hal Platform
C_SOURCES := $(foreach d,$(SRC_DIRS),$(wildcard $(d)/*.c))   Drivers/STM32F4xx_LL_Driver/Src/stm32f4xx_ll_rcc.c   Drivers/STM32F4xx_LL_Driver/Src/stm32f4xx_ll_utils.c
ASM_SOURCES := Platform/startup_stm32f405xx.s
LDSCRIPT    := STM32F405RGTx_FLASH.ld

MCU     := -mcpu=cortex-m4 -mthumb -mfpu=fpv4-sp-d16 -mfloat-abi=hard
BOARD   ?= esc
ifeq ($(BOARD),disc)
BOARD_DEF := -DBOARD_DISCOVERY
else
BOARD_DEF := -DBOARD_ESC
endif
BUILD   := build/$(BOARD)
ifeq ($(SIM),1)
BOARD_DEF += -DMOTOR_SIM
BUILD   := build/$(BOARD)-sim
endif
DEFS    := -DSTM32F405xx -DUSE_FULL_LL_DRIVER -DHSE_VALUE=8000000U $(BOARD_DEF)
INCS    := -IConfig -I$(BUILD) $(addprefix -I,$(SRC_DIRS)) \
           -IDrivers/CMSIS/Core/Include \
           -IDrivers/CMSIS/Device/ST/STM32F4xx/Include \
           -IDrivers/STM32F4xx_LL_Driver/Inc
OPT     ?= -O2 -g3
CFLAGS  := $(MCU) $(DEFS) $(INCS) $(OPT) -std=c11 -Wall -Wextra -Wshadow -Wdouble-promotion \
           -fdata-sections -ffunction-sections -fno-common -MMD -MP
ASFLAGS := $(MCU) $(DEFS) -g3
LDFLAGS := $(MCU) -T$(LDSCRIPT) --specs=nano.specs --specs=nosys.specs \
           -Wl,--gc-sections -Wl,-Map=$(BUILD)/$(TARGET).map,--cref -Wl,--print-memory-usage -Wl,--no-warn-rwx-segments -lm

OBJS := $(addprefix $(BUILD)/,$(C_SOURCES:.c=.o)) $(addprefix $(BUILD)/,$(ASM_SOURCES:.s=.o))

all: $(BUILD)/$(TARGET).elf $(BUILD)/$(TARGET).hex $(BUILD)/$(TARGET).bin
	$(SIZE) $(BUILD)/$(TARGET).elf

$(BUILD)/Drivers/%.o: CFLAGS += -Wno-unused-parameter

$(BUILD)/%.o: %.c
	@mkdir -p $(dir $@)
	$(CC) -c $(CFLAGS) $< -o $@

$(BUILD)/%.o: %.s
	@mkdir -p $(dir $@)
	$(AS) -c $(ASFLAGS) $< -o $@

$(BUILD)/ui_blob.h: Tools/dashboard.html Tools/embed_ui.py Tools/stlink.js
	@mkdir -p $(BUILD)
	python Tools/embed_ui.py $< $@

$(BUILD)/App/main.o: $(BUILD)/ui_blob.h

$(BUILD)/$(TARGET).elf: $(OBJS) $(LDSCRIPT)
	$(CC) $(OBJS) $(LDFLAGS) -o $@

$(BUILD)/%.hex: $(BUILD)/%.elf
	$(OBJCOPY) -O ihex $< $@
$(BUILD)/%.bin: $(BUILD)/%.elf
	$(OBJCOPY) -O binary -S $< $@

flash: $(BUILD)/$(TARGET).elf
	-python Tools/dev/dbg.py --release
	openocd -f interface/stlink.cfg -f target/stm32f4x.cfg -c "program $< verify reset exit"

exe: build/BLDC-ESC.exe
DRV_GZ := $(wildcard Tools/desktop/driver/*.gz)
build/BLDC-ESC.exe: Tools/desktop/BldcEscApp.cs Tools/desktop/gamepad_panel.html Tools/desktop/runs_panel.html Tools/desktop/tune_panel.html Tools/dashboard.html Tools/stlink.js $(DRV_GZ)
	@mkdir -p build
	C:/Windows/Microsoft.NET/Framework64/v4.0.30319/csc.exe -nologo -target:winexe -codepage:65001 -optimize+ -define:GAMEPAD -r:System.Web.Extensions.dll -r:System.Windows.Forms.dll -r:System.Drawing.dll -r:System.IO.Compression.dll $(foreach f,$(DRV_GZ),-resource:$(subst /,\,$(f)),$(notdir $(f))) -resource:Tools\desktop\gamepad_panel.html,gamepad_panel.html -resource:Tools\desktop\runs_panel.html,runs_panel.html -resource:Tools\desktop\tune_panel.html,tune_panel.html -resource:Tools\dashboard.html,dashboard.html -resource:Tools\stlink.js,stlink.js -out:$(subst /,\,$@) $(subst /,\,$<)

clean:
	rm -rf $(BUILD)

-include $(OBJS:.o=.d)
.PHONY: exe all clean flash
