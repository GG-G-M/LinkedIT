# LinkedIT — Phone

The Android half. A Kotlin app that will eventually carry the transport, the
foreground service, clipboard and notification listeners.

**Status:** scaffold only. It is not wired to the PC yet, and it will not build
from the command line until the Gradle wrapper exists.

## Opening it

Open the `phone/` folder in **Android Studio**. On first sync it will:

1. create the Gradle wrapper (`gradlew`, `gradle-wrapper.jar`),
2. download the Android Gradle Plugin and Kotlin plugin,
3. build the debug APK.

Commit the generated `gradle/wrapper/` files afterwards so CI can build the
phone later.

## What is here

```
phone/
├── settings.gradle.kts
├── build.gradle.kts
├── gradle.properties
└── app/
    ├── build.gradle.kts
    └── src/main/
        ├── AndroidManifest.xml
        ├── kotlin/io/github/gggm/linkedit/MainActivity.kt
        └── res/values/strings.xml
```

The `applicationId` is `io.github.gggm.linkedit`. It cannot contain hyphens, so
the GitHub username `GG-G-M` becomes `gggm` here. Decide it now — it cannot
change after a Play Store release.
