import org.jetbrains.kotlin.gradle.dsl.JvmTarget

plugins {
    id("com.android.application")
    id("org.jetbrains.kotlin.android")
    id("org.jetbrains.kotlin.plugin.compose")
}

android {
    namespace = "com.xyron.xrnet"
    compileSdk = 35

    defaultConfig {
        applicationId = "com.xyron.xrnet"
        minSdk = 21
        targetSdk = 35
        versionCode = 11
        versionName = "3.2.2"
        resourceConfigurations += listOf("tr")
    }

    // Release anahtari ortam degiskenlerinden gelir; anahtar repoya girmez. Yoksa debug anahtariyla imzalanir.
    val releaseKeystore = System.getenv("XR_KEYSTORE_FILE")?.let(::file)?.takeIf { it.isFile }
    signingConfigs {
        if (releaseKeystore != null) {
            create("release") {
                storeFile = releaseKeystore
                storePassword = System.getenv("XR_KEYSTORE_PASSWORD")
                keyAlias = System.getenv("XR_KEY_ALIAS")
                keyPassword = System.getenv("XR_KEY_PASSWORD")
            }
        }
    }

    buildTypes {
        release {
            isMinifyEnabled = true
            isShrinkResources = true
            proguardFiles(getDefaultProguardFile("proguard-android-optimize.txt"), "proguard-rules.pro")
            signingConfig = signingConfigs.findByName("release") ?: signingConfigs.getByName("debug")
        }
    }

    compileOptions {
        sourceCompatibility = JavaVersion.VERSION_17
        targetCompatibility = JavaVersion.VERSION_17
    }

    // VPN paketlerini SOCKS'a tasiyan hev-socks5-tunnel kaynaktan derlenir (git submodule: src/main/jni).
    // externalNativeBuild yerine elle ndk-build: proje yolundaki bosluk ("XR Net") ndk-build'i bozuyor, goreli yol bozmaz.
    ndkVersion = "28.2.13676358"
    sourceSets["main"].jniLibs.srcDir("build/ndk/libs")

    buildFeatures { compose = true }
}

val ndkBuild by tasks.registering(Exec::class) {
    val ndkDir = android.ndkDirectory
    val script = if (System.getProperty("os.name").startsWith("Windows")) "ndk-build.cmd" else "ndk-build"
    workingDir = projectDir
    inputs.dir("src/main/jni")
    outputs.dir("build/ndk/libs")
    commandLine(
        File(ndkDir, script).path,
        "NDK_PROJECT_PATH=.", "APP_BUILD_SCRIPT=src/main/jni/Android.mk", "NDK_APPLICATION_MK=src/main/jni/Application.mk",
        "NDK_OUT=build/ndk/obj", "NDK_LIBS_OUT=build/ndk/libs", "-j8",
    )
}
tasks.named("preBuild") { dependsOn(ndkBuild) }

kotlin {
    compilerOptions { jvmTarget.set(JvmTarget.JVM_17) }
}

dependencies {
    val composeBom = platform("androidx.compose:compose-bom:2024.12.01")
    implementation(composeBom)
    implementation("androidx.compose.ui:ui")
    implementation("androidx.compose.foundation:foundation")
    implementation("androidx.compose.animation:animation")
    implementation("androidx.compose.material3:material3")
    implementation("androidx.activity:activity-compose:1.9.3")
    implementation("androidx.core:core-ktx:1.15.0")
    testImplementation("junit:junit:4.13.2")
    testImplementation("org.json:json:20240303") // Android'deki org.json birim testinde bos gelir
}
