package io.github.gggm.linkedit

import android.os.Handler
import android.os.Looper
import org.json.JSONObject
import java.io.BufferedReader
import java.io.BufferedWriter
import java.io.InputStreamReader
import java.io.OutputStreamWriter
import java.net.InetSocketAddress
import java.net.Socket
import java.net.SocketTimeoutException
import java.net.URI
import java.net.URLDecoder
import java.util.Locale
import java.util.concurrent.Executors

class PairingException(message: String) : Exception(message)

/** The QR / pasted pairing link, parsed and validated. */
data class PairingLink(
    val host: String,
    val port: Int,
    val token: String,
    val pcPublicKey: ByteArray,
    val pcName: String,
    val protocolVersion: Int
) {
    companion object {
        fun parse(text: String?): PairingLink {
            val trimmed = text?.trim().orEmpty()
            if (trimmed.isEmpty()) {
                throw PairingException("That pairing link is empty.")
            }

            val uri = try {
                URI(trimmed.replace("\r", "").replace("\n", ""))
            } catch (_: Exception) {
                throw PairingException("That is not a LinkedIT pairing QR code.")
            }

            if (!uri.scheme.equals("linkedit", ignoreCase = true) ||
                !uri.host.equals("pair", ignoreCase = true)
            ) {
                throw PairingException("That is not a LinkedIT pairing QR code.")
            }

            val query = HashMap<String, String>()
            val rawQuery = uri.rawQuery ?: ""
            for (part in rawQuery.split('&')) {
                if (part.isEmpty()) continue
                val split = part.split('=', limit = 2)
                val key = try {
                    URLDecoder.decode(split[0], "UTF-8")
                } catch (_: Exception) {
                    split[0]
                }
                val value = if (split.size == 2) {
                    try {
                        URLDecoder.decode(split[1], "UTF-8")
                    } catch (_: Exception) {
                        split[1]
                    }
                } else {
                    ""
                }
                query[key] = value
            }

            val version = query["v"]?.trim()?.toIntOrNull()
                ?: throw PairingException("The pairing link is missing its protocol version.")
            if (version != TrustCrypto.PROTOCOL_VERSION) {
                throw PairingException(
                    "Protocol mismatch: this QR is v$version, LinkedIT speaks v${TrustCrypto.PROTOCOL_VERSION}."
                )
            }

            val host = query["h"]?.trim().orEmpty()
            if (host.isEmpty()) {
                throw PairingException("The pairing link is missing the PC address.")
            }

            val port = query["p"]?.trim()?.toIntOrNull()
            if (port == null || port !in 1..65535) {
                throw PairingException("The pairing link has an invalid port.")
            }

            val token = TrustCrypto.normalizeToken(query["t"])
                ?: throw PairingException("The pairing link has an invalid one-time code.")

            val keyBytes = TrustCrypto.base64UrlDecode(query["k"])
            if (keyBytes == null || !TrustCrypto.validateEcPublicKey(keyBytes)) {
                throw PairingException("The pairing link does not contain a valid PC key.")
            }

            val name = query["n"]?.trim().orEmpty().ifEmpty { "LinkedIT PC" }
            return PairingLink(host, port, token, keyBytes, name, version)
        }
    }
}

sealed class PairingResult {
    data class Paired(val pc: PairedPc) : PairingResult()
    data class Failed(val message: String) : PairingResult()
}

/**
 * One pairing attempt over TCP: pair.hello -> pair.waiting (shows the 6-digit
 * code) -> user confirms -> pair.confirm (signed) -> pair.accepted (verified
 * against the PC key from the QR) or pair.rejected.
 */
class PairingClient(
    private val link: PairingLink,
    private val identity: DeviceIdentity,
    private val onWaiting: (pcName: String, codeDisplay: String, codeDigits: String) -> Unit,
    private val onResult: (PairingResult) -> Unit
) {
    private val main = Handler(Looper.getMainLooper())
    private val worker = Executors.newSingleThreadExecutor()
    private val writeLock = Any()

    @Volatile
    private var socket: Socket? = null

    @Volatile
    private var writer: BufferedWriter? = null

    @Volatile
    private var cancelled = false

    @Volatile
    private var finished = false

    @Volatile
    private var waitingCode: String? = null

    @Volatile
    private var confirmSent = false

    fun start() {
        worker.execute { runPairing() }
    }

    fun confirm(codeDigits: String) {
        if (cancelled || confirmSent) return
        val code = waitingCode ?: return
        if (code != codeDigits) return
        confirmSent = true
        Thread({
            try {
                val pcFingerprint = TrustCrypto.fingerprint(link.pcPublicKey)
                val transcript = TrustCrypto.pairConfirmTranscript(
                    link.token, code, pcFingerprint, identity.fingerprint
                )
                val message = JSONObject()
                    .put("type", "pair.confirm")
                    .put("token", link.token)
                    .put("code", code)
                    .put("signature", identity.signText(transcript))
                send(message)
            } catch (e: Exception) {
                finish(PairingResult.Failed(e.message ?: "Could not sign the confirmation."))
            }
        }, "linkedit-pair-confirm").start()
    }

    fun cancel() {
        if (cancelled) return
        cancelled = true
        try {
            send(JSONObject().put("type", "pair.cancel"))
        } catch (_: Exception) {
        }
        closeSocket()
        worker.shutdownNow()
    }

    private fun runPairing() {
        try {
            val sock = Socket()
            sock.connect(InetSocketAddress(link.host, link.port), 6000)
            sock.soTimeout = 15_000
            socket = sock
            if (cancelled) {
                closeSocket()
                return
            }

            val reader = BufferedReader(InputStreamReader(sock.getInputStream(), Charsets.UTF_8))
            val streamWriter =
                BufferedWriter(OutputStreamWriter(sock.getOutputStream(), Charsets.UTF_8))
            synchronized(writeLock) { writer = streamWriter }

            send(
                JSONObject()
                    .put("type", "pair.hello")
                    .put("protocolVersion", TrustCrypto.PROTOCOL_VERSION)
                    .put("appVersion", BuildConfig.VERSION_NAME)
                    .put("token", link.token)
                    .put("deviceId", identity.deviceId)
                    .put("name", identity.name)
                    .put("model", identity.model)
                    .put("platform", identity.platform)
                    .put("publicKey", identity.publicKeyBase64)
            )

            val firstLine = reader.readLine()
                ?: throw PairingException("The PC closed the connection.")
            val reply = JSONObject(firstLine)
            when (reply.optString("type")) {
                "pair.rejected" -> throw PairingException(
                    reply.optString("reason").ifBlank { "The PC rejected the pairing code." }
                )
                "pair.waiting" -> Unit
                else -> throw PairingException("Unexpected reply from the PC.")
            }

            if (reply.optInt("protocolVersion", 0) != TrustCrypto.PROTOCOL_VERSION) {
                throw PairingException("Protocol mismatch: the PC answered with a different protocol version.")
            }

            if (reply.optString("pcPublicKey") != TrustCrypto.base64(link.pcPublicKey)) {
                throw PairingException("The PC's key did not match the QR code.")
            }

            val code = reply.optString("code")
            val expected = TrustCrypto.confirmationCode(
                link.pcPublicKey, identity.publicKeySpki, link.token
            )
            if (code != expected) {
                throw PairingException("The PC's code did not match this phone. Start again with a new code.")
            }

            waitingCode = code
            val pcName = reply.optString("pcName").ifBlank { link.pcName }
            if (cancelled) return
            main.post {
                if (!cancelled) onWaiting(pcName, TrustCrypto.formatCode(code), code)
            }

            sock.soTimeout = 0
            while (!cancelled) {
                val line = try {
                    reader.readLine()
                } catch (e: Exception) {
                    if (cancelled) return
                    throw e
                } ?: break
                val message = JSONObject(line)
                when (message.optString("type")) {
                    "pair.accepted" -> {
                        if (!confirmSent) {
                            throw PairingException("The PC approved before this phone confirmed the code.")
                        }
                        val pc = verifyAccepted(message, code)
                        finish(PairingResult.Paired(pc))
                        return
                    }
                    "pair.rejected" -> throw PairingException(
                        message.optString("reason").ifBlank { "Pairing was rejected." }
                    )
                    else -> continue
                }
            }

            if (!cancelled) {
                finish(PairingResult.Failed("The PC closed the connection before approving."))
            }
        } catch (e: PairingException) {
            finish(PairingResult.Failed(e.message ?: "Pairing failed."))
        } catch (_: SocketTimeoutException) {
            finish(PairingResult.Failed("The PC did not answer in time. Check that LinkedIT is open on the PC and try again."))
        } catch (e: Exception) {
            if (!cancelled) {
                finish(
                    PairingResult.Failed(
                        "Could not pair with ${link.host}:${link.port} — ${e.message ?: "connection failed"}"
                    )
                )
            }
        } finally {
            closeSocket()
            worker.shutdown()
        }
    }

    private fun verifyAccepted(message: JSONObject, code: String): PairedPc {
        if (message.optInt("protocolVersion", 0) != TrustCrypto.PROTOCOL_VERSION) {
            throw PairingException("Protocol mismatch in the PC's approval.")
        }
        if (message.optString("code") != code) {
            throw PairingException("The PC's approval did not match this pairing code.")
        }
        val pcDeviceId = message.optString("pcDeviceId")
        if (pcDeviceId.isBlank()) {
            throw PairingException("The PC's approval was missing its identity.")
        }
        val linkKey = TrustCrypto.base64(link.pcPublicKey)
        if (message.optString("pcPublicKey") != linkKey) {
            throw PairingException("The PC's approval key did not match the QR code.")
        }
        val pcFingerprint = TrustCrypto.fingerprint(link.pcPublicKey)
        val transcript = TrustCrypto.pairAcceptTranscript(
            link.token, code, pcFingerprint, identity.fingerprint
        )
        if (!TrustCrypto.verifySignature(
                link.pcPublicKey,
                transcript.toByteArray(Charsets.UTF_8),
                message.optString("signature")
            )
        ) {
            throw PairingException("The PC's approval signature was not valid.")
        }

        val granted = ArrayList<String>()
        val array = message.optJSONArray("grantedPermissions")
        if (array != null) {
            for (index in 0 until array.length()) {
                val permission = array.optString(index).trim().lowercase(Locale.US)
                if (permission.isNotEmpty() && permission in PhoneTrustStore.KNOWN_PERMISSIONS) {
                    granted.add(permission)
                }
            }
        }
        val pcName = message.optString("pcName").ifBlank { link.pcName }
        return PairedPc(
            deviceId = pcDeviceId,
            name = pcName,
            publicKey = linkKey,
            fingerprint = pcFingerprint,
            host = link.host,
            port = link.port,
            pairedAt = System.currentTimeMillis(),
            lastSeenAt = null,
            permissions = granted.distinct().sorted()
        )
    }

    private fun send(message: JSONObject) {
        synchronized(writeLock) {
            val streamWriter = writer ?: throw PairingException("The connection is not open.")
            streamWriter.write(message.toString())
            streamWriter.newLine()
            streamWriter.flush()
        }
    }

    private fun finish(result: PairingResult) {
        if (cancelled || finished) return
        finished = true
        main.post { if (!cancelled) onResult(result) }
    }

    private fun closeSocket() {
        synchronized(writeLock) { writer = null }
        val current = socket
        socket = null
        try {
            current?.close()
        } catch (_: Exception) {
        }
    }
}
