# LinkedIT - Phone

The Android half. A Kotlin app carrying the updater today, and the transport,
foreground service, clipboard and notification listeners next.

**Status:** early. The app has a working in-app updater (checks GitHub Releases,
downloads the signed APK, verifies its checksum and installs it over itself). It
is not wired to the PC yet.

## Building

Gradle wrapper 8.9 is committed. Use JDK 17 or newer (JDK 21 in CI) and Android
SDK platform 35 with build-tools 35.0.1:

```powershell
cd phone
$env:JAVA_HOME = "C:\Program Files\Eclipse Adoptium\jdk-21.0.11.10-hotspot"
.\gradlew.bat :app:assembleDebug --no-daemon
```

The debug APK lands in `app\build\outputs\apk\debug\app-debug.apk`.

### Signed release build

Release versions come from the git tag (`vX.Y.Z` -> `versionName X.Y.Z`,
`versionCode X*10000 + Y*100 + Z`). The release keystore is supplied through
environment variables and never lives in the repository:

| Variable | Value |
|---|---|
| `LINKEDIT_KEYSTORE` | path to the `.jks` keystore |
| `LINKEDIT_KEYSTORE_PASSWORD` | keystore password |
| `LINKEDIT_KEY_ALIAS` | key alias |
| `LINKEDIT_KEY_PASSWORD` | key password |

```powershell
.\gradlew.bat :app:assembleRelease "-PversionName=0.2.0" "-PversionCode=200" --no-daemon
```

The same values are stored as GitHub Actions secrets
(`ANDROID_KEYSTORE_BASE64`, `ANDROID_KEYSTORE_PASSWORD`, `ANDROID_KEY_ALIAS`,
`ANDROID_KEY_PASSWORD`) and used by `.github/workflows/release.yml` when a `v*`
tag is pushed.

**Never lose the release keystore.** Android only installs an update over the
existing app when it is signed with the same key and has a higher
`versionCode`. A new key means every user must uninstall and reinstall.

## How OTA works

`UpdateManager.kt` asks GitHub for the latest release, compares the release
version with the installed `versionCode`, downloads the `.apk` asset into the
app cache, checks it against the release's `SHA256SUMS.txt`, then commits a
`PackageInstaller` self-update session. On Android 12+ with "Install unknown
apps" allowed for LinkedIT this installs silently; otherwise the system shows
its one-tap confirmation screen. `InstallResultReceiver.kt` handles both
callbacks.

## What is here

```
phone/
├── settings.gradle.kts
├── build.gradle.kts
├── gradle.properties
├── gradlew / gradlew.bat / gradle/wrapper/
└── app/
    ├── build.gradle.kts
    └── src/main/
        ├── AndroidManifest.xml
        ├── kotlin/io/github/gggm/linkedit/
        │   ├── MainActivity.kt
        │   ├── UpdateManager.kt
        │   └── InstallResultReceiver.kt
        └── res/values/strings.xml
```

The `applicationId` is `io.github.gggm.linkedit`. It cannot contain hyphens, so
the GitHub username `GG-G-M` becomes `gggm` here. Decide it now - it cannot
change after a Play Store release.
