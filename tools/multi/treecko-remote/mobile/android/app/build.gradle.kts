plugins {
    id("com.android.application")
}

// Release signing comes from environment variables set by mobile/scripts/build-apk.ps1.
// The keystore lives outside the repo (%LOCALAPPDATA%\TreeckoRemote\android-signing).
val keystorePath: String? = System.getenv("TREECKO_KEYSTORE")
val keystorePassword: String? = System.getenv("TREECKO_KEYSTORE_PASSWORD")

android {
    namespace = "com.treeckoremote.app"
    compileSdk = 36

    defaultConfig {
        applicationId = "com.treeckoremote.app"
        minSdk = 29
        targetSdk = 36
        versionCode = 1
        versionName = "0.1.0"
    }

    signingConfigs {
        if (keystorePath != null && keystorePassword != null) {
            create("release") {
                storeFile = file(keystorePath)
                storePassword = keystorePassword
                keyAlias = "treecko-remote"
                keyPassword = keystorePassword
            }
        }
    }

    buildTypes {
        release {
            isMinifyEnabled = false
            signingConfig = signingConfigs.findByName("release") ?: signingConfigs.getByName("debug")
        }
    }

    buildFeatures {
        buildConfig = true
    }

    compileOptions {
        sourceCompatibility = JavaVersion.VERSION_17
        targetCompatibility = JavaVersion.VERSION_17
    }
}
