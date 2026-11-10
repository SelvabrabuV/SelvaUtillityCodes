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
        versionCode = 3
        versionName = "0.3.0"
        // Oldest Android System WebView major version that runs the phone UI (ES2022, WebCodecs).
        // Override for testing on old emulator images: gradlew -PtreeckoMinWebView=0 ...
        buildConfigField("int", "MIN_WEBVIEW_MAJOR", (project.findProperty("treeckoMinWebView") ?: "94").toString())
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

dependencies {
    // Google's QR scanner UI from Play services: no camera permission, scans the PC's code.
    implementation("com.google.android.gms:play-services-code-scanner:16.1.0")
    // ProxyController: the WebView reaches the PC through the in-app tunnel under a fixed name.
    implementation("androidx.webkit:webkit:1.18.0")
}
