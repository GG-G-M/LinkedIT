package io.github.gggm.linkedit

import android.graphics.Typeface
import android.os.Bundle
import android.os.Handler
import android.os.Looper
import android.view.View
import android.view.ViewGroup
import android.widget.LinearLayout
import android.widget.ProgressBar
import android.widget.ScrollView
import android.widget.TextView
import androidx.appcompat.app.AppCompatActivity
import androidx.appcompat.widget.AppCompatButton
import java.io.File
import java.util.Locale
import java.util.concurrent.Executors

/**
 * Minimal phone shell that also checks GitHub Releases for updates and installs
 * the signed APK in place. Interconnectivity features land here next.
 */
class MainActivity : AppCompatActivity() {

    private lateinit var versionText: TextView
    private lateinit var statusText: TextView
    private lateinit var detailsText: TextView
    private lateinit var progressBar: ProgressBar
    private lateinit var checkButton: AppCompatButton
    private lateinit var installButton: AppCompatButton

    private val worker = Executors.newSingleThreadExecutor()
    private val main = Handler(Looper.getMainLooper())

    private var latestRelease: ReleaseInfo? = null
    private var updateFile: File? = null
    private var busy = false
    private var awaitingInstallPermission = false
    private var alive = false

    private val installListener: (InstallEvent) -> Unit = { event ->
        if (alive) {
            when (event) {
                is InstallEvent.Succeeded -> {
                    busy = false
                    installButton.visibility = View.GONE
                    val version = latestRelease?.versionName ?: BuildConfig.VERSION_NAME
                    setStatus("Update installed. Reopen LinkedIT to use v$version.")
                }
                is InstallEvent.Failed -> {
                    busy = false
                    progressBar.visibility = View.GONE
                    installButton.visibility = View.VISIBLE
                    installButton.isEnabled = true
                    updateInstallButtonLabel()
                    setStatus(event.message)
                }
            }
        }
    }

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        setContentView(buildContentView())
        versionText.text = "Version ${BuildConfig.VERSION_NAME} (build ${BuildConfig.VERSION_CODE})"

        checkButton.setOnClickListener { checkForUpdates() }
        installButton.setOnClickListener { onInstallClicked() }
        UpdateEvents.listener = installListener
        alive = true

        checkForUpdates()
    }

    override fun onResume() {
        super.onResume()
        if (awaitingInstallPermission && UpdateManager.canInstallPackages(this)) {
            awaitingInstallPermission = false
            setStatus("Install permission granted. Tap the update button again.")
        }
    }

    override fun onDestroy() {
        alive = false
        if (UpdateEvents.listener === installListener) UpdateEvents.listener = null
        worker.shutdownNow()
        super.onDestroy()
    }

    private fun checkForUpdates() {
        if (busy) return
        busy = true
        checkButton.isEnabled = false
        installButton.visibility = View.GONE
        progressBar.visibility = View.GONE
        detailsText.text = ""
        setStatus("Checking for updates...")

        worker.execute {
            try {
                val release = UpdateManager.fetchLatestRelease()
                main.post {
                    if (!alive) return@post
                    busy = false
                    checkButton.isEnabled = true
                    if (release.versionCode > BuildConfig.VERSION_CODE) {
                        latestRelease = release
                        updateFile = null
                        setStatus("Update available: v${release.versionName}")
                        detailsText.text = summaryFor(release)
                        installButton.visibility = View.VISIBLE
                        installButton.isEnabled = true
                        updateInstallButtonLabel()
                    } else {
                        latestRelease = null
                        updateFile = null
                        setStatus("You're on the latest version (v${BuildConfig.VERSION_NAME}).")
                    }
                }
            } catch (e: UpdateException) {
                main.post {
                    if (!alive) return@post
                    busy = false
                    checkButton.isEnabled = true
                    setStatus(e.message ?: "Update check failed.")
                }
            } catch (e: Exception) {
                main.post {
                    if (!alive) return@post
                    busy = false
                    checkButton.isEnabled = true
                    setStatus("Update check failed: ${e.message ?: "unknown error"}")
                }
            }
        }
    }

    private fun onInstallClicked() {
        if (busy) return
        val release = latestRelease ?: return
        if (!UpdateManager.canInstallPackages(this)) {
            awaitingInstallPermission = true
            setStatus("Allow LinkedIT to install updates, then come back and tap the button again.")
            try {
                UpdateManager.openInstallPermissionSettings(this)
            } catch (e: Exception) {
                awaitingInstallPermission = false
                setStatus("Could not open the install permission screen.")
            }
            return
        }
        awaitingInstallPermission = false
        val downloaded = updateFile
        if (downloaded != null && downloaded.exists()) {
            startInstall(downloaded, release)
        } else {
            startDownload(release)
        }
    }

    private fun startDownload(release: ReleaseInfo) {
        busy = true
        installButton.isEnabled = false
        installButton.visibility = View.GONE
        progressBar.isIndeterminate = false
        progressBar.progress = 0
        progressBar.visibility = View.VISIBLE
        setStatus("Downloading v${release.versionName}... 0%")

        worker.execute {
            try {
                val file = UpdateManager.downloadApk(this, release) { percent, _, _ ->
                    main.post {
                        if (!alive) return@post
                        progressBar.visibility = View.VISIBLE
                        if (percent < 0) {
                            progressBar.isIndeterminate = true
                            setStatus("Downloading v${release.versionName}...")
                        } else {
                            progressBar.isIndeterminate = false
                            progressBar.progress = percent
                            setStatus("Downloading v${release.versionName}... $percent%")
                        }
                    }
                }
                main.post { if (alive) setStatus("Verifying the update...") }
                UpdateManager.verifyChecksum(release.checksumsUrl, file)
                main.post {
                    if (!alive) return@post
                    busy = false
                    updateFile = file
                    startInstall(file, release)
                }
            } catch (e: UpdateException) {
                main.post {
                    if (!alive) return@post
                    busy = false
                    progressBar.visibility = View.GONE
                    installButton.visibility = View.VISIBLE
                    installButton.isEnabled = true
                    updateInstallButtonLabel()
                    setStatus(e.message ?: "Download failed.")
                }
            } catch (e: Exception) {
                main.post {
                    if (!alive) return@post
                    busy = false
                    progressBar.visibility = View.GONE
                    installButton.visibility = View.VISIBLE
                    installButton.isEnabled = true
                    updateInstallButtonLabel()
                    setStatus("Download failed: ${e.message ?: "unknown error"}")
                }
            }
        }
    }

    private fun startInstall(file: File, release: ReleaseInfo) {
        busy = true
        progressBar.visibility = View.GONE
        installButton.visibility = View.GONE
        setStatus("Installing v${release.versionName}...")
        try {
            UpdateManager.installApk(applicationContext, file)
        } catch (e: UpdateException) {
            busy = false
            installButton.visibility = View.VISIBLE
            installButton.isEnabled = true
            updateInstallButtonLabel()
            setStatus(e.message ?: "Could not start the install.")
        } catch (e: Exception) {
            busy = false
            installButton.visibility = View.VISIBLE
            installButton.isEnabled = true
            updateInstallButtonLabel()
            setStatus("Could not start the install: ${e.message ?: "unknown error"}")
        }
    }

    private fun updateInstallButtonLabel() {
        val file = updateFile
        installButton.text = if (file != null && file.exists()) "Install update" else "Download and install"
    }

    private fun setStatus(message: String) {
        statusText.text = message
    }

    private fun summaryFor(release: ReleaseInfo): String = buildString {
        if (release.apkSize > 0) {
            append(String.format(Locale.US, "Download size: %.1f MB", release.apkSize / (1024.0 * 1024.0)))
        }
        val notes = release.notes.trim()
        if (notes.isNotEmpty()) {
            if (isNotEmpty()) append("\n\n")
            append(notes.take(700))
        }
    }

    private fun buildContentView(): View {
        val density = resources.displayMetrics.density
        fun dp(value: Int) = (value * density).toInt()

        val root = LinearLayout(this).apply {
            orientation = LinearLayout.VERTICAL
            setPadding(dp(24), dp(32), dp(24), dp(24))
        }

        val title = TextView(this).apply {
            text = "LinkedIT"
            textSize = 28f
            setTypeface(typeface, Typeface.BOLD)
        }
        versionText = TextView(this).apply { textSize = 14f }
        statusText = TextView(this).apply { textSize = 16f }
        detailsText = TextView(this).apply { textSize = 14f }
        progressBar = ProgressBar(this, null, android.R.attr.progressBarStyleHorizontal).apply {
            max = 100
            visibility = View.GONE
        }
        checkButton = AppCompatButton(this).apply { text = "Check for updates" }
        installButton = AppCompatButton(this).apply {
            text = "Download and install"
            visibility = View.GONE
        }

        root.addView(title)
        root.addView(versionText)
        root.addView(statusText, LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT).apply {
            topMargin = dp(24)
        })
        root.addView(detailsText, LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT).apply {
            topMargin = dp(12)
        })
        root.addView(progressBar, LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT).apply {
            topMargin = dp(16)
        })
        root.addView(checkButton, LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT).apply {
            topMargin = dp(24)
        })
        root.addView(installButton, LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT).apply {
            topMargin = dp(8)
        })

        return ScrollView(this).apply { addView(root) }
    }
}
