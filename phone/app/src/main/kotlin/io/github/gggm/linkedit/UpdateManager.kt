package io.github.gggm.linkedit

import android.app.PendingIntent
import android.content.Context
import android.content.Intent
import android.content.pm.PackageInstaller
import android.net.Uri
import android.os.Build
import android.provider.Settings
import org.json.JSONException
import org.json.JSONObject
import java.io.File
import java.io.IOException
import java.net.HttpURLConnection
import java.net.URL
import java.security.MessageDigest

/** Where the updater looks for published builds. */
private const val REPO = "GG-G-M/LinkedIT"

/** A published GitHub Release that carries a signed APK and its checksum. */
data class ReleaseInfo(
    val versionName: String,
    val versionCode: Int,
    val tagName: String,
    val apkName: String,
    val apkUrl: String,
    val apkSize: Long,
    val checksumsUrl: String,
    val notes: String,
    val htmlUrl: String,
)

/** A failure the user can read; [message] is shown as-is on the phone screen. */
class UpdateException(message: String) : Exception(message)

object UpdateManager {

    const val ACTION_INSTALL_RESULT = "io.github.gggm.linkedit.action.INSTALL_RESULT"

    private val VERSION_RE = Regex("^v?(\\d+)\\.(\\d+)\\.(\\d+)$")

    /**
     * Splits a release tag such as `v0.2.1` into its display name and a
     * versionCode that strictly increases with every release.
     * Keep in sync with the formula in `.github/workflows/release.yml`.
     */
    fun parseVersion(tag: String): Pair<String, Int>? {
        val match = VERSION_RE.matchEntire(tag.trim()) ?: return null
        val major = match.groupValues[1].toIntOrNull() ?: return null
        val minor = match.groupValues[2].toIntOrNull() ?: return null
        val patch = match.groupValues[3].toIntOrNull() ?: return null
        if (minor > 99 || patch > 99) return null
        val code = major * 10000 + minor * 100 + patch
        if (code < 1) return null
        return "$major.$minor.$patch" to code
    }

    private fun openConnection(url: String): HttpURLConnection =
        (URL(url).openConnection() as HttpURLConnection).apply {
            connectTimeout = 15_000
            readTimeout = 30_000
            instanceFollowRedirects = true
            setRequestProperty("User-Agent", "LinkedIT/${BuildConfig.VERSION_NAME}")
        }

    /** Reads the latest non-prerelease GitHub Release. Blocking; call off the main thread. */
    fun fetchLatestRelease(): ReleaseInfo {
        val conn = openConnection("https://api.github.com/repos/$REPO/releases/latest").apply {
            setRequestProperty("Accept", "application/vnd.github+json")
            setRequestProperty("X-GitHub-Api-Version", "2022-11-28")
        }
        try {
            val status = conn.responseCode
            if (status != 200) {
                val remaining = conn.getHeaderField("X-RateLimit-Remaining")
                throw UpdateException(
                    when {
                        status == 404 -> "No release has been published yet."
                        (status == 403 || status == 429) && remaining == "0" ->
                            "GitHub's hourly request limit was reached. Try again a little later."
                        else -> "GitHub returned HTTP $status while checking for updates."
                    }
                )
            }
            val body = conn.inputStream.bufferedReader(Charsets.UTF_8).use { it.readText() }
            val json = JSONObject(body)
            val tagName = json.optString("tag_name")
            val parsed = parseVersion(tagName)
                ?: throw UpdateException("The latest release tag \"$tagName\" is not a version number.")

            var apkName: String? = null
            var apkUrl: String? = null
            var apkSize = 0L
            var checksumsUrl: String? = null
            val assets = json.optJSONArray("assets")
            if (assets != null) {
                for (i in 0 until assets.length()) {
                    val asset = assets.getJSONObject(i)
                    val name = asset.optString("name")
                    when {
                        name.endsWith(".apk", ignoreCase = true) && apkName == null -> {
                            apkName = name
                            apkUrl = asset.optString("browser_download_url")
                            apkSize = asset.optLong("size")
                        }
                        name == "SHA256SUMS.txt" -> {
                            checksumsUrl = asset.optString("browser_download_url")
                        }
                    }
                }
            }
            if (apkName.isNullOrBlank() || apkUrl.isNullOrBlank()) {
                throw UpdateException("The latest release does not include an APK.")
            }
            if (checksumsUrl.isNullOrBlank()) {
                throw UpdateException("The latest release does not include SHA256SUMS.txt.")
            }

            return ReleaseInfo(
                versionName = parsed.first,
                versionCode = parsed.second,
                tagName = tagName,
                apkName = apkName,
                apkUrl = apkUrl,
                apkSize = apkSize,
                checksumsUrl = checksumsUrl,
                notes = json.optString("body"),
                htmlUrl = json.optString("html_url"),
            )
        } catch (e: UpdateException) {
            throw e
        } catch (e: JSONException) {
            throw UpdateException("The release information from GitHub could not be read.")
        } catch (e: IOException) {
            throw UpdateException("Could not reach GitHub. Check your internet connection.")
        } finally {
            conn.disconnect()
        }
    }

    /**
     * Downloads the release APK into the app cache. [onProgress] receives
     * percent (-1 if size is unknown), bytes read and total bytes. Blocking.
     */
    fun downloadApk(
        context: Context,
        release: ReleaseInfo,
        onProgress: (Int, Long, Long) -> Unit,
    ): File {
        val dir = File(context.cacheDir, "updates").apply { mkdirs() }
        val target = File(dir, release.apkName)
        val part = File(dir, release.apkName + ".part")
        if (part.exists()) part.delete()

        val conn = openConnection(release.apkUrl).apply {
            setRequestProperty("Accept", "application/octet-stream")
        }
        try {
            val status = conn.responseCode
            if (status != 200) throw UpdateException("Download failed with HTTP $status.")
            val total = conn.contentLengthLong.takeIf { it > 0 } ?: release.apkSize
            var read = 0L
            var lastPercent = -2
            conn.inputStream.use { input ->
                part.outputStream().use { output ->
                    val buffer = ByteArray(64 * 1024)
                    while (true) {
                        val count = input.read(buffer)
                        if (count < 0) break
                        output.write(buffer, 0, count)
                        read += count
                        val percent = if (total > 0) ((read * 100) / total).toInt().coerceIn(0, 100) else -1
                        if (percent != lastPercent) {
                            lastPercent = percent
                            onProgress(percent, read, total)
                        }
                    }
                }
            }
            if (release.apkSize > 0 && read != release.apkSize) {
                throw UpdateException("The download was incomplete ($read of ${release.apkSize} bytes).")
            }
            if (target.exists()) target.delete()
            if (!part.renameTo(target)) throw UpdateException("Could not finish saving the update file.")
            return target
        } catch (e: UpdateException) {
            part.delete()
            throw e
        } catch (e: IOException) {
            part.delete()
            throw UpdateException("The download was interrupted. Check your connection and try again.")
        } finally {
            conn.disconnect()
        }
    }

    private fun sha256Hex(file: File): String {
        val digest = MessageDigest.getInstance("SHA-256")
        file.inputStream().use { input ->
            val buffer = ByteArray(64 * 1024)
            while (true) {
                val count = input.read(buffer)
                if (count < 0) break
                digest.update(buffer, 0, count)
            }
        }
        return digest.digest().joinToString("") { "%02x".format(it) }
    }

    /** Checks the APK against the release's SHA256SUMS.txt; deletes it on a mismatch. Blocking. */
    fun verifyChecksum(checksumsUrl: String, apkFile: File) {
        val conn = openConnection(checksumsUrl).apply {
            setRequestProperty("Accept", "application/octet-stream")
        }
        try {
            val status = conn.responseCode
            if (status != 200) throw UpdateException("Could not fetch the checksum file (HTTP $status).")
            val text = conn.inputStream.bufferedReader(Charsets.UTF_8).use { it.readText() }
            val expected = text.lineSequence()
                .mapNotNull { line ->
                    val parts = line.trim().split(Regex("\\s+"))
                    if (parts.size >= 2 && parts[1].removePrefix("*") == apkFile.name) parts[0].lowercase() else null
                }
                .firstOrNull()
                ?: throw UpdateException("The checksum file does not list ${apkFile.name}.")
            val actual = sha256Hex(apkFile)
            if (!actual.equals(expected, ignoreCase = true)) {
                apkFile.delete()
                throw UpdateException("The update failed its checksum check and was discarded.")
            }
        } catch (e: UpdateException) {
            throw e
        } catch (e: IOException) {
            throw UpdateException("Could not verify the update checksum. Check your connection and try again.")
        } finally {
            conn.disconnect()
        }
    }

    /** True when LinkedIT is allowed to install packages (the "Install unknown apps" toggle). */
    fun canInstallPackages(context: Context): Boolean =
        context.packageManager.canRequestPackageInstalls()

    fun openInstallPermissionSettings(context: Context) {
        val intent = Intent(
            Settings.ACTION_MANAGE_UNKNOWN_APP_SOURCES,
            Uri.parse("package:${context.packageName}"),
        ).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK)
        context.startActivity(intent)
    }

    /**
     * Hands the APK to the system package installer as a self-update session.
     * On Android 12+ with the permission granted this installs without a prompt;
     * otherwise the system sends back STATUS_PENDING_USER_ACTION and
     * [InstallResultReceiver] opens its confirmation screen.
     */
    fun installApk(context: Context, apkFile: File) {
        val installer = context.packageManager.packageInstaller
        val params = PackageInstaller.SessionParams(PackageInstaller.SessionParams.MODE_FULL_INSTALL).apply {
            setSize(apkFile.length())
            if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.S) {
                setRequireUserAction(PackageInstaller.SessionParams.USER_ACTION_NOT_REQUIRED)
            }
        }
        val sessionId = installer.createSession(params)
        val session = installer.openSession(sessionId)
        try {
            session.openWrite("base.apk", 0, apkFile.length()).use { output ->
                apkFile.inputStream().use { it.copyTo(output) }
                session.fsync(output)
            }
            val resultIntent = Intent(context, InstallResultReceiver::class.java)
                .setAction(ACTION_INSTALL_RESULT)
            val flags = PendingIntent.FLAG_UPDATE_CURRENT or PendingIntent.FLAG_MUTABLE
            val pendingIntent = PendingIntent.getBroadcast(context, sessionId, resultIntent, flags)
            session.commit(pendingIntent.intentSender)
        } catch (e: Exception) {
            runCatching { session.abandon() }
            throw UpdateException("Could not start the install: ${e.message ?: "unknown error"}")
        } finally {
            session.close()
        }
    }
}
