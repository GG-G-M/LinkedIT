package io.github.gggm.linkedit

import android.content.Intent
import android.os.Build
import android.os.Bundle
import android.os.Handler
import android.os.Looper
import android.view.View
import android.widget.ImageButton
import android.widget.ProgressBar
import android.widget.ScrollView
import android.widget.TextView
import androidx.appcompat.app.AppCompatActivity
import androidx.appcompat.widget.AppCompatButton
import java.io.File
import java.util.Locale
import java.util.concurrent.Executors

/**
 * Phone home: real device report, honest tool index, and the in-app OTA
 * updater that checks GitHub Releases and installs the signed APK in place.
 */
class MainActivity : AppCompatActivity() {

    private enum class StatusKind { INFO, SUCCESS, ERROR }

    private lateinit var scroll: ScrollView
    private lateinit var versionText: TextView
    private lateinit var statusText: TextView
    private lateinit var detailsText: TextView
    private lateinit var progressBar: ProgressBar
    private lateinit var primaryButton: AppCompatButton
    private lateinit var refreshButton: ImageButton
    private lateinit var updateCard: View

    private val worker = Executors.newSingleThreadExecutor()
    private val main = Handler(Looper.getMainLooper())
    private var clipboardBridge: ClipboardBridgeWriter? = null

    private var latestRelease: ReleaseInfo? = null
    private var updateFile: File? = null
    private var busy = false
    private var installedPendingRestart = false
    private var awaitingInstallPermission = false
    private var alive = false

    private val installListener: (InstallEvent) -> Unit = { event ->
        if (alive) {
            when (event) {
                is InstallEvent.Succeeded -> {
                    busy = false
                    installedPendingRestart = true
                    progressBar.visibility = View.GONE
                    val version = latestRelease?.versionName ?: BuildConfig.VERSION_NAME
                    setStatus("Update installed. Reopen LinkedIT to use v$version.", StatusKind.SUCCESS)
                    refreshActionBar()
                }
                is InstallEvent.Failed -> {
                    busy = false
                    progressBar.visibility = View.GONE
                    setStatus(event.message, StatusKind.ERROR)
                    refreshActionBar()
                }
            }
        }
    }

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        setContentView(R.layout.activity_main)
        bindViews()
        bindDeviceReport()
        clipboardBridge = ClipboardBridgeWriter(this)

        versionText.text = "Version ${BuildConfig.VERSION_NAME} (build ${BuildConfig.VERSION_CODE})"

        primaryButton.setOnClickListener { onPrimaryClicked() }
        refreshButton.setOnClickListener { checkForUpdates() }
        findViewById<View>(R.id.tileUpdate).setOnClickListener {
            scroll.post { scroll.smoothScrollTo(0, updateCard.top) }
        }
        val openPairing = View.OnClickListener {
            startActivity(Intent(this, PairingActivity::class.java))
        }
        findViewById<View>(R.id.openPairingCard).setOnClickListener(openPairing)
        findViewById<View>(R.id.openPairingButton).setOnClickListener(openPairing)

        UpdateEvents.listener = installListener
        alive = true

        refreshActionBar()
        checkForUpdates()
    }

    override fun onResume() {
        super.onResume()
        clipboardBridge?.start()
        if (awaitingInstallPermission && UpdateManager.canInstallPackages(this)) {
            awaitingInstallPermission = false
            setStatus("Install permission granted. Tap the update button again.", StatusKind.INFO)
        }
    }

    override fun onPause() {
        clipboardBridge?.stop()
        super.onPause()
    }

    override fun onDestroy() {
        clipboardBridge?.stop()
        clipboardBridge = null
        alive = false
        if (UpdateEvents.listener === installListener) UpdateEvents.listener = null
        worker.shutdownNow()
        super.onDestroy()
    }

    private fun bindViews() {
        scroll = findViewById(R.id.scroll)
        versionText = findViewById(R.id.versionText)
        statusText = findViewById(R.id.statusText)
        detailsText = findViewById(R.id.detailsText)
        progressBar = findViewById(R.id.progressBar)
        primaryButton = findViewById(R.id.primaryButton)
        refreshButton = findViewById(R.id.refreshButton)
        updateCard = findViewById(R.id.updateCard)
    }

    /** Everything here comes straight from Build.* and BuildConfig; nothing is invented. */
    private fun bindDeviceReport() {
        val manufacturer = Build.MANUFACTURER
            .replaceFirstChar { if (it.isLowerCase()) it.titlecase(Locale.US) else it.toString() }
        val model = Build.MODEL
        val abi = Build.SUPPORTED_ABIS.firstOrNull() ?: "unknown"

        findViewById<TextView>(R.id.stampText).text = "ANDROID ${Build.VERSION.RELEASE}"
        findViewById<TextView>(R.id.kickerDevice).text = "$manufacturer $model".uppercase(Locale.US)
        findViewById<TextView>(R.id.deviceNameValue).text = model
        findViewById<TextView>(R.id.deviceNoteValue).text = manufacturer
        findViewById<TextView>(R.id.androidValue).text = Build.VERSION.RELEASE
        findViewById<TextView>(R.id.androidNoteValue).text = "API ${Build.VERSION.SDK_INT}"
        findViewById<TextView>(R.id.appVersionValue).text = "v${BuildConfig.VERSION_NAME}"
        findViewById<TextView>(R.id.appBuildValue).text = "build ${BuildConfig.VERSION_CODE}"
        findViewById<TextView>(R.id.abiValue).text = abi
    }

    private fun onPrimaryClicked() {
        if (busy || installedPendingRestart) return
        if (latestRelease != null) onInstallClicked() else checkForUpdates()
    }

    private fun refreshActionBar() {
        refreshButton.isEnabled = !busy && !installedPendingRestart
        when {
            installedPendingRestart -> {
                primaryButton.isEnabled = false
                primaryButton.text = "REOPEN TO FINISH"
            }
            busy -> {
                primaryButton.isEnabled = false
                primaryButton.text = "WORKING…"
            }
            latestRelease != null -> {
                primaryButton.isEnabled = true
                val downloaded = updateFile
                primaryButton.text = if (downloaded != null && downloaded.exists()) {
                    "INSTALL UPDATE"
                } else {
                    "DOWNLOAD & INSTALL"
                }
            }
            else -> {
                primaryButton.isEnabled = true
                primaryButton.text = "CHECK FOR UPDATES"
            }
        }
    }

    private fun checkForUpdates() {
        if (busy || installedPendingRestart) return
        busy = true
        latestRelease = null
        detailsText.text = ""
        detailsText.visibility = View.GONE
        progressBar.visibility = View.GONE
        setStatus("Checking for updates...", StatusKind.INFO)
        refreshActionBar()

        worker.execute {
            try {
                val release = UpdateManager.fetchLatestRelease()
                main.post {
                    if (!alive) return@post
                    busy = false
                    if (release.versionCode > BuildConfig.VERSION_CODE) {
                        latestRelease = release
                        updateFile = null
                        setStatus("Update available: v${release.versionName}", StatusKind.INFO)
                        detailsText.text = summaryFor(release)
                        detailsText.visibility = View.VISIBLE
                    } else {
                        latestRelease = null
                        updateFile = null
                        setStatus("You're on the latest version (v${BuildConfig.VERSION_NAME}).", StatusKind.SUCCESS)
                    }
                    refreshActionBar()
                }
            } catch (e: UpdateException) {
                main.post {
                    if (!alive) return@post
                    busy = false
                    setStatus(e.message ?: "Update check failed.", StatusKind.ERROR)
                    refreshActionBar()
                }
            } catch (e: Exception) {
                main.post {
                    if (!alive) return@post
                    busy = false
                    setStatus("Update check failed: ${e.message ?: "unknown error"}", StatusKind.ERROR)
                    refreshActionBar()
                }
            }
        }
    }

    private fun onInstallClicked() {
        if (busy) return
        val release = latestRelease ?: return
        if (!UpdateManager.canInstallPackages(this)) {
            awaitingInstallPermission = true
            setStatus("Allow LinkedIT to install updates, then come back and tap the button again.", StatusKind.INFO)
            try {
                UpdateManager.openInstallPermissionSettings(this)
            } catch (e: Exception) {
                awaitingInstallPermission = false
                setStatus("Could not open the install permission screen.", StatusKind.ERROR)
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
        progressBar.isIndeterminate = false
        progressBar.progress = 0
        progressBar.visibility = View.VISIBLE
        setStatus("Downloading v${release.versionName}... 0%", StatusKind.INFO)
        refreshActionBar()

        worker.execute {
            try {
                val file = UpdateManager.downloadApk(this, release) { percent, _, _ ->
                    main.post {
                        if (!alive) return@post
                        progressBar.visibility = View.VISIBLE
                        if (percent < 0) {
                            progressBar.isIndeterminate = true
                            setStatus("Downloading v${release.versionName}...", StatusKind.INFO)
                        } else {
                            progressBar.isIndeterminate = false
                            progressBar.progress = percent
                            setStatus("Downloading v${release.versionName}... $percent%", StatusKind.INFO)
                        }
                    }
                }
                main.post {
                    if (alive) {
                        progressBar.isIndeterminate = true
                        progressBar.visibility = View.VISIBLE
                        setStatus("Verifying the update...", StatusKind.INFO)
                    }
                }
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
                    setStatus(e.message ?: "Download failed.", StatusKind.ERROR)
                    refreshActionBar()
                }
            } catch (e: Exception) {
                main.post {
                    if (!alive) return@post
                    busy = false
                    progressBar.visibility = View.GONE
                    setStatus("Download failed: ${e.message ?: "unknown error"}", StatusKind.ERROR)
                    refreshActionBar()
                }
            }
        }
    }

    private fun startInstall(file: File, release: ReleaseInfo) {
        busy = true
        progressBar.visibility = View.GONE
        setStatus("Installing v${release.versionName}...", StatusKind.INFO)
        refreshActionBar()
        try {
            UpdateManager.installApk(applicationContext, file)
        } catch (e: UpdateException) {
            busy = false
            setStatus(e.message ?: "Could not start the install.", StatusKind.ERROR)
            refreshActionBar()
        } catch (e: Exception) {
            busy = false
            setStatus("Could not start the install: ${e.message ?: "unknown error"}", StatusKind.ERROR)
            refreshActionBar()
        }
    }

    private fun setStatus(message: String, kind: StatusKind) {
        statusText.text = message
        statusText.setBackgroundResource(
            when (kind) {
                StatusKind.INFO -> R.drawable.bg_status_info
                StatusKind.SUCCESS -> R.drawable.bg_status_success
                StatusKind.ERROR -> R.drawable.bg_status_error
            }
        )
        statusText.setTextColor(
            getColor(
                when (kind) {
                    StatusKind.INFO -> R.color.ink
                    StatusKind.SUCCESS -> R.color.success
                    StatusKind.ERROR -> R.color.danger
                }
            )
        )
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
}
