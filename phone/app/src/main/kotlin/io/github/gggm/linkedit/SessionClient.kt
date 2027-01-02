package io.github.gggm.linkedit

import org.json.JSONObject
import java.io.BufferedReader
import java.io.BufferedWriter
import java.io.InputStreamReader
import java.io.OutputStreamWriter
import java.net.InetSocketAddress
import java.net.Socket
import java.security.KeyPairGenerator
import java.security.interfaces.ECPrivateKey
import java.security.spec.ECGenParameterSpec

data class SessionResult(
    val ok: Boolean,
    val message: String,
    val grantedPermissions: List<String> = emptyList()
)

/**
 * Authenticated session handshake plus one encrypted ping/pong round trip.
 * The phone signs session.hello with its Keystore identity, verifies the PC's
 * signature against the saved PC key, derives a one-time P-256 ECDH key and
 * exchanges an AES-256-GCM encrypted ping.
 */
object SessionClient {
    fun test(pc: PairedPc, identity: DeviceIdentity): SessionResult {
        try {
            Socket().use { socket ->
                socket.connect(InetSocketAddress(pc.host, pc.port), 6000)
                socket.soTimeout = 10_000
                val reader =
                    BufferedReader(InputStreamReader(socket.getInputStream(), Charsets.UTF_8))
                val writer =
                    BufferedWriter(OutputStreamWriter(socket.getOutputStream(), Charsets.UTF_8))

                fun send(message: JSONObject) {
                    writer.write(message.toString())
                    writer.newLine()
                    writer.flush()
                }

                val nonce = TrustCrypto.base64(TrustCrypto.randomBytes(TrustCrypto.NONCE_BYTES))
                val ephGenerator = KeyPairGenerator.getInstance("EC")
                ephGenerator.initialize(ECGenParameterSpec("secp256r1"))
                val ephPair = ephGenerator.generateKeyPair()
                val phoneEphSpki = ephPair.public.encoded
                val phoneEphBase64 = TrustCrypto.base64(phoneEphSpki)

                val helloTranscript = TrustCrypto.sessionHelloTranscript(
                    identity.deviceId,
                    nonce,
                    phoneEphBase64,
                    TrustCrypto.PROTOCOL_VERSION,
                    BuildConfig.VERSION_NAME
                )
                send(
                    JSONObject()
                        .put("type", "session.hello")
                        .put("protocolVersion", TrustCrypto.PROTOCOL_VERSION)
                        .put("appVersion", BuildConfig.VERSION_NAME)
                        .put("deviceId", identity.deviceId)
                        .put("nonce", nonce)
                        .put("ephPublicKey", phoneEphBase64)
                        .put("signature", identity.signText(helloTranscript))
                )

                val firstLine = reader.readLine()
                    ?: return SessionResult(false, "The PC closed the connection.")
                val reply = JSONObject(firstLine)
                when (reply.optString("type")) {
                    "session.denied" -> return SessionResult(
                        false,
                        reply.optString("reason").ifBlank { "The PC denied the session." }
                    )
                    "session.accepted" -> Unit
                    else -> return SessionResult(false, "Unexpected reply from the PC.")
                }

                if (reply.optInt("protocolVersion", 0) != TrustCrypto.PROTOCOL_VERSION) {
                    return SessionResult(false, "Protocol mismatch in the PC's session reply.")
                }
                if (reply.optString("deviceId") != identity.deviceId) {
                    return SessionResult(false, "The PC's session reply was for a different device.")
                }

                val pcNonce = reply.optString("pcNonce")
                val pcEphBase64 = reply.optString("ephPublicKey")
                val granted = ArrayList<String>()
                reply.optJSONArray("grantedPermissions")?.let { array ->
                    for (index in 0 until array.length()) {
                        val permission = array.optString(index)
                        if (permission.isNotBlank()) granted.add(permission)
                    }
                }

                val acceptTranscript = TrustCrypto.sessionAcceptTranscript(
                    identity.deviceId,
                    nonce,
                    pcNonce,
                    phoneEphBase64,
                    pcEphBase64,
                    TrustCrypto.PROTOCOL_VERSION,
                    granted
                )
                val pcSpki = try {
                    TrustCrypto.base64Decode(pc.publicKey)
                } catch (_: Exception) {
                    return SessionResult(false, "The saved PC key is damaged. Pair it again.")
                }
                if (!TrustCrypto.verifySignature(
                        pcSpki,
                        acceptTranscript.toByteArray(Charsets.UTF_8),
                        reply.optString("signature")
                    )
                ) {
                    return SessionResult(false, "The PC's session signature was not valid.")
                }

                val pcEphSpki = try {
                    TrustCrypto.base64Decode(pcEphBase64)
                } catch (_: Exception) {
                    return SessionResult(false, "The PC's session key was not valid.")
                }
                if (!TrustCrypto.validateEcPublicKey(pcEphSpki)) {
                    return SessionResult(false, "The PC's session key was not valid.")
                }

                val sharedSecret = TrustCrypto.deriveEcdhSecret(
                    ephPair.private as ECPrivateKey,
                    pcEphSpki
                )
                val sessionTranscript = TrustCrypto.sessionKeyTranscript(
                    identity.deviceId,
                    nonce,
                    pcNonce,
                    phoneEphBase64,
                    pcEphBase64,
                    TrustCrypto.PROTOCOL_VERSION,
                    granted
                )
                val sessionKey = TrustCrypto.deriveSessionKey(sharedSecret, sessionTranscript)
                val associatedData = TrustCrypto.sha256(sessionTranscript)

                val pingPlain = JSONObject()
                    .put("type", "ping")
                    .put("seq", 1L)
                    .toString()
                    .toByteArray(Charsets.UTF_8)
                val (pingIv, pingData) = TrustCrypto.aesGcmEncrypt(
                    sessionKey,
                    TrustCrypto.randomBytes(TrustCrypto.GCM_NONCE_BYTES),
                    pingPlain,
                    associatedData
                )
                send(
                    JSONObject()
                        .put("type", "session.enc")
                        .put("iv", pingIv)
                        .put("data", pingData)
                )

                val pongLine = reader.readLine()
                    ?: return SessionResult(false, "The PC closed the session before the encrypted reply.")
                val pongWrap = JSONObject(pongLine)
                if (pongWrap.optString("type") != "session.enc") {
                    return SessionResult(false, "Unexpected session reply from the PC.")
                }
                val pongPlain = try {
                    TrustCrypto.aesGcmDecrypt(
                        sessionKey,
                        pongWrap.optString("iv"),
                        pongWrap.optString("data"),
                        associatedData
                    )
                } catch (_: Exception) {
                    return SessionResult(false, "The PC's encrypted reply could not be verified.")
                }
                val pong = JSONObject(String(pongPlain, Charsets.UTF_8))
                if (pong.optString("type") != "pong" || pong.optLong("seq", -1L) != 1L) {
                    return SessionResult(false, "The PC's encrypted reply did not answer the ping.")
                }

                try {
                    send(JSONObject().put("type", "session.goodbye"))
                } catch (_: Exception) {
                }

                val permissionText = if (granted.isEmpty()) {
                    "no permissions"
                } else {
                    granted.joinToString(" + ")
                }
                return SessionResult(
                    true,
                    "Encrypted session authenticated · $permissionText",
                    granted
                )
            }
        } catch (e: Exception) {
            return SessionResult(
                false,
                "Could not reach the PC at ${pc.host}:${pc.port} — ${e.message ?: e.javaClass.simpleName}"
            )
        }
    }
}
