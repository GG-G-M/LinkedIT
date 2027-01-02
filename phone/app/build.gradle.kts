plugins {
    id("com.android.application")
    id("org.jetbrains.kotlin.android")
}

// Release versions come from the git tag in CI (-PversionName= -PversionCode=).
// Local builds fall back to the defaults below.
val appVersionName: String = providers.gradleProperty("versionName").orElse("0.1.0").get()
val appVersionCode: Int = providers.gradleProperty("versionCode").orElse("1").get().toInt()

// The release keystore is supplied through environment variables (CI secrets or
// a local shell). It never lives in the repository.
val releaseKeystorePath: String? = System.getenv("LINKEDIT_KEYSTORE")?.takeIf { it.isNotBlank() }

android {
    namespace = "io.github.gggm.linkedit"
    compileSdk = 35

    defaultConfig {
        applicationId = "io.github.gggm.linkedit"
        minSdk = 26
        targetSdk = 35
        versionCode = appVersionCode
        versionName = appVersionName
    }

    signingConfigs {
        if (releaseKeystorePath != null) {
            create("release") {
                storeFile = file(releaseKeystorePath)
                storePassword = System.getenv("LINKEDIT_KEYSTORE_PASSWORD")
                keyAlias = System.getenv("LINKEDIT_KEY_ALIAS")
                keyPassword = System.getenv("LINKEDIT_KEY_PASSWORD")
            }
        }
    }

    buildTypes {
        release {
            isMinifyEnabled = false
            if (releaseKeystorePath != null) {
                signingConfig = signingConfigs.getByName("release")
            }
        }
    }

    buildFeatures {
        buildConfig = true
    }

    compileOptions {
        sourceCompatibility = JavaVersion.VERSION_17
        targetCompatibility = JavaVersion.VERSION_17
    }

    kotlinOptions {
        jvmTarget = "17"
    }
}

dependencies {
    implementation("androidx.core:core-ktx:1.13.1")
    implementation("androidx.appcompat:appcompat:1.7.0")
    implementation("com.journeyapps:zxing-android-embedded:4.3.0")
}
