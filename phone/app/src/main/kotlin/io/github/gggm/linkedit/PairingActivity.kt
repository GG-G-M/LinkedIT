package io.github.gggm.linkedit

import android.Manifest
import android.content.Intent
import android.content.pm.PackageManager
import android.os.Bundle
import android.os.Handler
import android.os.Looper
import android.view.View
import android.widget.Button
import android.widget.EditText
import android.widget.ImageButton
import android.widget.LinearLayout
import android.widget.ScrollView
import android.widget.TextView
import androidx.activity.result.contract.ActivityResultContracts
import androidx.appcompat.app.AppCompatActivity
import androidx.core.content.ContextCompat
import com.journeyapps.barcodescanner.ScanContract
import com.journeyapps.barcodescanner.ScanOptions
import java.text.SimpleDateFormat
import java.util.Date
import java.util.Locale
import java.util.concurrent.Executors

/**
 * Trusted pairing: scan or paste the PC's one-time QR link, compare the
 * 6-digit confirmation on both screens, approve on the PC, then test an
 * authenticated encrypted session with any paired PC.
 */
class PairingActivity : AppCompatActivity() {

    private enum class StatusKind { INFO, SUCCESS, ERROR }

    private lateinit var scroll: ScrollView
    private lateinit var statusView: TextView
    private lateinit var linkInput: EditText
    private lateinit var scanButton: Button
    private lateinit var pairButton: Button
    private lateinit var confirmCard: View
    private lateinit var waitingPcName: TextView
    private lateinit var waitingPcMeta: TextView
    private lateinit var codeText: TextView
    private lateinit var waitingStatus: TextView
    private lateinit var confirmButton: Button
    private lateinit var cancelButton: Button
    private lateinit var pcCount: TextView
    private lateinit var emptyPcs: View
    private lateinit var pcList: LinearLayout

    private val worker = Executors.newSingleThreadExecutor()
    private val main = Handler(Looper.getMainLooper())
    private lateinit var store: PhoneTrustStore
    private lateinit var identity: DeviceIdentity

    private var pairingClient: PairingClient? = null
    private var waitingCodeDigits: String? = null
    private var attemptId = 0
    private var sessionBusy = false
    private var alive = false

    private val scanLauncher = registerForActivityResult(ScanContract()) { result ->
        val contents = result.contents
        if (!contents.isNullOrBlank()) {
            linkInput.setText(contents)
            startPairing(contents)
        }
    }

    private val cameraPermissionLauncher =
        registerForActivityResult(ActivityResultContracts.RequestPermission()) { granted ->
            if (granted) {
                launchScanner()
            } else {
                setStatus(
                    "Camera permission is needed to scan the QR. Paste the link instead.",
                    StatusKind.ERROR
                )
            }
        }

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        setContentView(R.layout.activity_pairing)
        alive = true

        store = PhoneTrustStore(this)
        identity = DeviceIdentity.loadOrCreate(this)

        bindViews()
        bindIdentity()
        refreshPcs()

        findViewById<ImageButton>(R.id.backButton).setOnClickListener { finish() }
        scanButton.setOnClickListener { onScanClicked() }
        pairButton.setOnClickListener { startPairing(linkInput.text.toString()) }
        confirmButton.setOnClickListener { onConfirmClicked() }
        cancelButton.setOnClickListener { onCancelClicked() }

        setStatus("Ready. Scan the QR on the PC or paste its link.", StatusKind.INFO)
        handleIncomingIntent(intent)
    }

    override fun onNewIntent(intent: Intent) {
        super.onNewIntent(intent)
        setIntent(intent)
        handleIncomingIntent(intent)
    }

    private fun handleIncomingIntent(intent: Intent?) {
        if (intent == null) return
        val incoming = intent.getStringExtra(EXTRA_LINK) ?: intent.dataString
        if (!incoming.isNullOrBlank()) {
            linkInput.setText(incoming)
            if (intent.data != null) {
                startPairing(incoming)
            }
        }
    }

    override fun onDestroy() {
        alive = false
        attemptId++
        pairingClient?.cancel()
        pairingClient = null
        worker.shutdownNow()
        super.onDestroy()
    }

    private fun bindViews() {
        scroll = findViewById(R.id.scroll)
        statusView = findViewById(R.id.pairStatus)
        linkInput = findViewById(R.id.linkInput)
        scanButton = findViewById(R.id.scanButton)
        pairButton = findViewById(R.id.pairButton)
        confirmCard = findViewById(R.id.confirmCard)
        waitingPcName = findViewById(R.id.waitingPcName)
        waitingPcMeta = findViewById(R.id.waitingPcMeta)
        codeText = findViewById(R.id.codeText)
        waitingStatus = findViewById(R.id.waitingStatus)
        confirmButton = findViewById(R.id.confirmButton)
        cancelButton = findViewById(R.id.cancelButton)
        pcCount = findViewById(R.id.pcCount)
        emptyPcs = findViewById(R.id.emptyPcs)
        pcList = findViewById(R.id.pcList)
    }

    private fun bindIdentity() {
        findViewById<TextView>(R.id.phoneName).text = identity.name
        findViewById<TextView>(R.id.phoneDeviceId).text = identity.deviceId
        findViewById<TextView>(R.id.phoneFingerprint).text = "KEY ${identity.fingerprintDisplay}"
    }

    private fun onScanClicked() {
        if (ContextCompat.checkSelfPermission(this, Manifest.permission.CAMERA) ==
            PackageManager.PERMISSION_GRANTED
        ) {
            launchScanner()
        } else {
            cameraPermissionLauncher.launch(Manifest.permission.CAMERA)
        }
    }

    private fun launchScanner() {
        val options = ScanOptions()
            .setDesiredBarcodeFormats(ScanOptions.QR_CODE)
            .setPrompt("Scan the pairing QR code on the PC")
            .setBeepEnabled(false)
            .setOrientationLocked(true)
            .setBarcodeImageEnabled(false)
        try {
            scanLauncher.launch(options)
        } catch (e: Exception) {
            setStatus(
                "Could not open the camera scanner: ${e.message ?: "unknown error"}",
                StatusKind.ERROR
            )
        }
    }

    private fun startPairing(linkText: String) {
        val link = try {
            PairingLink.parse(linkText)
        } catch (e: PairingException) {
            setStatus(e.message ?: "That pairing link is not valid.", StatusKind.ERROR)
            return
        }

        pairingClient?.cancel()
        attemptId++
        val attempt = attemptId
        waitingCodeDigits = null
        codeText.text = ""
        confirmCard.visibility = View.GONE
        setBusyPairing(true)
        setStatus("Connecting to ${link.pcName} at ${link.host}:${link.port}…", StatusKind.INFO)

        val client = PairingClient(
            link = link,
            identity = identity,
            onWaiting = { pcName, codeDisplay, codeDigits ->
                main.post {
                    if (alive && attempt == attemptId) {
                        showWaiting(link, pcName, codeDisplay, codeDigits)
                    }
                }
            },
            onResult = { result ->
                main.post {
                    if (alive && attempt == attemptId) {
                        handleResult(result)
                    }
                }
            }
        )
        pairingClient = client
        client.start()
    }

    private fun showWaiting(
        link: PairingLink,
        pcName: String,
        codeDisplay: String,
        codeDigits: String
    ) {
        waitingCodeDigits = codeDigits
        confirmCard.visibility = View.VISIBLE
        waitingPcName.text = pcName
        val shortKey = TrustCrypto.formatFingerprint(
            TrustCrypto.fingerprint(link.pcPublicKey), 4
        ).uppercase(Locale.US)
        waitingPcMeta.text = "PC KEY $shortKey · ${link.host}:${link.port}"
        codeText.text = codeDisplay
        waitingStatus.text = "Compare these digits with the PC. Tap confirm only if they match."
        confirmButton.isEnabled = true
        confirmButton.text = "DIGITS MATCH — CONFIRM"
        cancelButton.isEnabled = true
        setStatus("Code received from $pcName. Check that both screens show the same digits.", StatusKind.INFO)
        scroll.post { scroll.smoothScrollTo(0, confirmCard.top) }
    }

    private fun onConfirmClicked() {
        val client = pairingClient ?: return
        val code = waitingCodeDigits ?: return
        confirmButton.isEnabled = false
        confirmButton.text = "WAITING FOR PC…"
        waitingStatus.text = "CONFIRMED ON PHONE · WAITING FOR THE PC USER TO APPROVE"
        setStatus("Waiting for approval on the PC. Tap APPROVE & TRUST there if the digits match.", StatusKind.INFO)
        client.confirm(code)
    }

    private fun onCancelClicked() {
        if (pairingClient == null && confirmCard.visibility != View.VISIBLE) return
        attemptId++
        val client = pairingClient
        pairingClient = null
        client?.cancel()
        waitingCodeDigits = null
        codeText.text = ""
        confirmCard.visibility = View.GONE
        setBusyPairing(false)
        setStatus("Pairing cancelled. Nothing was saved.", StatusKind.INFO)
    }

    private fun handleResult(result: PairingResult) {
        pairingClient = null
        waitingCodeDigits = null
        codeText.text = ""
        confirmCard.visibility = View.GONE
        setBusyPairing(false)
        when (result) {
            is PairingResult.Paired -> {
                val stored = store.upsert(result.pc)
                linkInput.setText("")
                setStatus("Paired with ${stored.name}. ${stored.name} is now a trusted PC.", StatusKind.SUCCESS)
                refreshPcs()
            }
            is PairingResult.Failed -> setStatus(result.message, StatusKind.ERROR)
        }
    }

    private fun setBusyPairing(busy: Boolean) {
        pairButton.isEnabled = !busy
        scanButton.isEnabled = !busy
    }

    private fun refreshPcs() {
        val pcs = store.getAll()
        pcCount.text = if (pcs.size == 1) "1 PAIRED" else "${pcs.size} PAIRED"
        emptyPcs.visibility = if (pcs.isEmpty()) View.VISIBLE else View.GONE
        pcList.removeAllViews()

        val dateFormat = SimpleDateFormat("dd MMM yyyy · HH:mm", Locale.US)
        for (pc in pcs) {
            val row = layoutInflater.inflate(R.layout.item_paired_pc, pcList, false)
            row.findViewById<TextView>(R.id.pcName).text = pc.name
            val paired = if (pc.pairedAt > 0) {
                dateFormat.format(Date(pc.pairedAt))
            } else {
                "unknown date"
            }
            row.findViewById<TextView>(R.id.pcMeta).text = "${pc.address} · PAIRED $paired"
            row.findViewById<TextView>(R.id.pcFingerprint).text = "PC KEY ${pc.fingerprintDisplay}"
            row.findViewById<TextView>(R.id.pcPermissions).text = permissionsLine(pc.permissions)
            row.findViewById<Button>(R.id.testSessionButton).setOnClickListener {
                runSessionTest(pc, row)
            }
            row.findViewById<Button>(R.id.unpairButton).setOnClickListener { removePc(pc) }
            pcList.addView(row)
        }
    }

    private fun permissionsLine(permissions: List<String>): String {
        if (permissions.isEmpty()) {
            return "PERMISSIONS · NONE GRANTED BY PC"
        }
        return "PERMISSIONS · " + permissions.joinToString(" + ") { it.uppercase(Locale.US) }
    }

    private fun removePc(pc: PairedPc) {
        if (!store.remove(pc.deviceId)) return
        setStatus(
            "Removed ${pc.name} from this phone. The PC still trusts this phone until you unpair it in PC Settings.",
            StatusKind.INFO
        )
        refreshPcs()
    }

    private fun runSessionTest(pc: PairedPc, row: View) {
        if (sessionBusy) {
            setStatus("A session test is already running.", StatusKind.INFO)
            return
        }
        sessionBusy = true
        val testButton = row.findViewById<Button>(R.id.testSessionButton)
        val sessionStatus = row.findViewById<TextView>(R.id.sessionStatusText)
        testButton.isEnabled = false
        sessionStatus.visibility = View.VISIBLE
        sessionStatus.text = "TESTING SESSION · SIGNING HANDSHAKE…"
        sessionStatus.setTextColor(getColor(R.color.ink_soft))
        setStatus("Testing an authenticated session with ${pc.name}…", StatusKind.INFO)

        worker.execute {
            val result = SessionClient.test(pc, identity)
            main.post {
                if (!alive) return@post
                sessionBusy = false
                testButton.isEnabled = true
                if (result.ok) {
                    sessionStatus.text = "OK · ${result.message}"
                    sessionStatus.setTextColor(getColor(R.color.success))
                    setStatus("${pc.name}: ${result.message}", StatusKind.SUCCESS)
                    val updated = store.touch(
                        pc.deviceId,
                        System.currentTimeMillis(),
                        result.grantedPermissions
                    )
                    if (updated != null) {
                        row.findViewById<TextView>(R.id.pcPermissions).text =
                            permissionsLine(updated.permissions)
                    }
                } else {
                    sessionStatus.text = "FAILED · ${result.message}"
                    sessionStatus.setTextColor(getColor(R.color.danger))
                    setStatus("${pc.name}: ${result.message}", StatusKind.ERROR)
                }
            }
        }
    }

    private fun setStatus(message: String, kind: StatusKind) {
        statusView.text = message
        statusView.setBackgroundResource(
            when (kind) {
                StatusKind.INFO -> R.drawable.bg_status_info
                StatusKind.SUCCESS -> R.drawable.bg_status_success
                StatusKind.ERROR -> R.drawable.bg_status_error
            }
        )
        statusView.setTextColor(
            getColor(
                when (kind) {
                    StatusKind.INFO -> R.color.ink
                    StatusKind.SUCCESS -> R.color.success
                    StatusKind.ERROR -> R.color.danger
                }
            )
        )
    }

    companion object {
        const val EXTRA_LINK = "linkedit.intent.extra.LINK"
    }
}
