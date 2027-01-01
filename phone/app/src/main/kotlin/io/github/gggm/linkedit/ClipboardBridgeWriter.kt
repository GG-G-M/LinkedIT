package io.github.gggm.linkedit

import android.content.ClipboardManager
import android.content.Context
import android.os.Build
import android.util.Base64
import java.io.File
import java.nio.charset.StandardCharsets

/**
 * Writes the phone clipboard's text to a small bridge file that the PC's
 * clipboard module reads over adb.
 *
 * Android 10+ only lets the app that has input focus read the clipboard, so
 * this listener only fires while LinkedIT is open in front. The file lives in
 * the app's own external files directory, so it needs no storage permission.
 * Each write carries a timestamp prefix so the PC can tell two identical
 * copies apart.
 */
class ClipboardBridgeWriter(context: Context) {

    private val appContext = context.applicationContext
    private val clipboard =
        appContext.getSystemService(Context.CLIPBOARD_SERVICE) as ClipboardManager
    private val bridgeFile: File? by lazy {
        File(appContext.getExternalFilesDir(null) ?: appContext.filesDir, FILE_NAME)
    }

    private val listener = ClipboardManager.OnPrimaryClipChangedListener {
        publishCurrentClip()
    }

    private var registered = false

    /** Starts listening for phone copies. Call from onResume. */
    fun start() {
        if (!registered) {
            clipboard.addPrimaryClipChangedListener(listener)
            registered = true
        }

        // Sync-on-open: publish whatever is already on the clipboard so a copy
        // made before opening LinkedIT still reaches the PC.
        publishCurrentClip()
    }

    /** Stops listening. Call from onPause. */
    fun stop() {
        if (registered) {
            clipboard.removePrimaryClipChangedListener(listener)
            registered = false
        }
    }

    private fun publishCurrentClip() {
        val text = readClipText() ?: return
        val file = bridgeFile ?: return

        try {
            val encoded = Base64.encodeToString(
                text.toByteArray(StandardCharsets.UTF_8),
                Base64.NO_WRAP
            )
            val payload = "${System.currentTimeMillis()}:$encoded"
            file.parentFile?.mkdirs()
            file.writeText(payload, StandardCharsets.US_ASCII)
        } catch (_: Exception) {
            // Storage unavailable or clipboard unreadable: the next copy retries.
        }
    }

    private fun readClipText(): String? {
        return try {
            if (!clipboard.hasPrimaryClip()) return null
            val clip = clipboard.primaryClip ?: return null
            if (clip.itemCount == 0) return null
            if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.Q &&
                clip.description?.mimeTypeCount == 1 &&
                clip.description.getMimeType(0) == "text/uri-list"
            ) {
                return null
            }

            val text = clip.getItemAt(0).coerceToText(appContext)?.toString()
            text?.takeIf { it.isNotEmpty() }
        } catch (_: Exception) {
            null
        }
    }

    private companion object {
        const val FILE_NAME = "clipboard-bridge.b64"
    }
}
