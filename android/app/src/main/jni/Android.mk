# hev-socks5-tunnel (MIT, https://github.com/heiher/hev-socks5-tunnel): VPN paketlerini yerel SOCKS5 sunucumuza tasir.
# Kutuphane hev'in kendi Android.mk'sindeki tarifle derlenir; tek fark xr-ping.c (gercek ping gecisi) ve onu lwip'e
# baglayan --wrap. hev'in kaynagi degistirilmez.
MY_PATH := $(call my-dir)
HEV := $(MY_PATH)/hev-socks5-tunnel

include $(HEV)/third-part/yaml/Android.mk
include $(HEV)/third-part/lwip/Android.mk
ENABLE_MEMALLOC_SLICE := 0
include $(HEV)/third-part/hev-task-system/Android.mk

LOCAL_PATH := $(MY_PATH)
SRCDIR := $(HEV)/src
include $(HEV)/build.mk

include $(CLEAR_VARS)
LOCAL_MODULE := hev-socks5-tunnel
LOCAL_SRC_FILES := $(patsubst $(SRCDIR)/%,hev-socks5-tunnel/src/%,$(SRCFILES)) xr-ping.c
LOCAL_C_INCLUDES := \
    $(HEV)/src \
    $(HEV)/src/misc \
    $(HEV)/src/core/include \
    $(HEV)/third-part/yaml/include \
    $(HEV)/third-part/lwip/src/include \
    $(HEV)/third-part/lwip/src/ports/include \
    $(HEV)/third-part/hev-task-system/include
LOCAL_CFLAGS += -DFD_SET_DEFINED -DSOCKLEN_T_DEFINED -DENABLE_LIBRARY
LOCAL_CFLAGS += -fno-stack-clash-protection $(VERSION_CFLAGS)
ifeq ($(TARGET_ARCH_ABI),armeabi-v7a)
LOCAL_CFLAGS += -mfpu=neon
endif
LOCAL_STATIC_LIBRARIES := yaml lwip hev-task-system
LOCAL_LDFLAGS += -Wl,-z,max-page-size=16384 -Wl,-z,common-page-size=16384 -Wl,--wrap=icmp_input
include $(BUILD_SHARED_LIBRARY)
