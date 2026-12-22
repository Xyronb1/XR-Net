APP_OPTIM := release
APP_PLATFORM := android-21
APP_ABI := armeabi-v7a arm64-v8a x86 x86_64
# Sadece JNI kutuphanesi: hev'in Android.mk'si ayrica komut satiri programi da derliyor, APK'ya girmesin
APP_MODULES := hev-socks5-tunnel
# JNI metotlari com.xyron.xrnet.core.TProxyService sinifina kaydedilir
APP_CFLAGS := -O3 -DPKGNAME=com/xyron/xrnet/core -DCLSNAME=TProxyService
APP_SUPPORT_FLEXIBLE_PAGE_SIZES := true
NDK_TOOLCHAIN_VERSION := clang
