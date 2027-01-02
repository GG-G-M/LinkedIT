package io.github.gggm.linkedit

import android.util.Base64
import java.security.KeyFactory
import java.security.KeyPair
import java.security.MessageDigest
import java.security.PrivateKey
import java.security.PublicKey
import java.security.SecureRandom
import java.security.Signature
import java.security.interfaces.ECPublicKey
import java.security.spec.X509EncodedKeySpec
import java.util.Locale
import javax.crypto.Cipher
import javax.crypto.KeyAgreement
import javax.crypto.Mac
import javax.crypto.spec.GCMParameterSpec
import javax.crypto.spec.SecretKeySpec

/**
 * Phone mirror of the PC's TrustCrypto. The transcript strings below are part
 * of protocol v2 and must match pc/src/LinkedIT.Core/Trust/TrustCrypto.cs
 * byte for byte; changing them requires bumping the protocol version.
 */
object TrustCrypto {
    const val PROTOCOL_VERSION = 2
    const val TOKEN_BYTES = 16
    const val NONCE_BYTES = 16
    const val AES_KEY_BYTES = 32
    const val GCM_NONCE_BYTES = 12
    const val GCM_TAG_BYTES = 16

    private val random = SecureRandom()

    fun sha256(data: ByteArray): ByteArray =
        MessageDigest.getInstance("SHA-256").digest(data)

    fun sha256(text: String): ByteArray = sha256(text.toByteArray(Charsets.UTF_8))

    fun hex(bytes: ByteArray): String =
        bytes.joinToString("") { String.format(Locale.US, "%02x", it.toInt() and 0xFF) }

    fun fingerprint(spki: ByteArray): String = hex(sha256(spki))

    fun deviceId(prefix: String, spki: ByteArray): String =
        "$prefix-${fingerprint(spki).take(16)}"

    fun formatFingerprint(hexText: String, groups: Int = 8): String {
        val text = hexText.lowercase(Locale.US)
        if (text.isEmpty()) return ""
        val builder = StringBuilder()
        var count = 0
        var index = 0
        while (index < text.length && count < groups) {
            if (count > 0) builder.append(' ')
            builder.append(text.substring(index, minOf(index + 4, text.length)))
            index += 4
            count++
        }
        return builder.toString()
    }

    fun formatToken(token: String): String = token.chunked(4).joinToString("-")

    fun formatCode(digits: String): String =
        if (digits.length == 6) "${digits.substring(0, 3)} ${digits.substring(3)}" else digits

    /** Bluetooth-style 6-digit confirmation derived from both public keys and the one-time token. */
    fun confirmationCode(pcSpki: ByteArray, phoneSpki: ByteArray, token: String): String {
        val pc = fingerprint(pcSpki)
        val phone = fingerprint(phoneSpki)
        val first = if (pc <= phone) pc else phone
        val second = if (pc <= phone) phone else pc
        val normalized = normalizeToken(token)
            ?: throw IllegalArgumentException("Pairing token must be 32 hex characters.")
        val hash = sha256("linkedit-pair-v2|$normalized|$first|$second")
        val value = ((hash[0].toLong() and 0xFF) shl 24) or
            ((hash[1].toLong() and 0xFF) shl 16) or
            ((hash[2].toLong() and 0xFF) shl 8) or
            (hash[3].toLong() and 0xFF)
        return String.format(Locale.US, "%06d", value % 1_000_000L)
    }

    fun normalizeToken(raw: String?): String? {
        val builder = StringBuilder()
        for (ch in raw.orEmpty()) {
            if (ch == ' ' || ch == '-' || ch == '\t' || ch == '\r' || ch == '\n' || ch == ':') {
                continue
            }
            if (ch !in "0123456789abcdefABCDEF") return null
            builder.append(ch.lowercaseChar())
        }
        return if (builder.length == TOKEN_BYTES * 2) builder.toString() else null
    }

    fun pairConfirmTranscript(
        token: String,
        codeDigits: String,
        pcFingerprint: String,
        phoneFingerprint: String
    ): String = "pair-confirm-v2|$token|$codeDigits|$pcFingerprint|$phoneFingerprint"

    fun pairAcceptTranscript(
        token: String,
        codeDigits: String,
        pcFingerprint: String,
        phoneFingerprint: String
    ): String = "pair-accept-v2|$token|$codeDigits|$pcFingerprint|$phoneFingerprint"

    fun sessionHelloTranscript(
        deviceId: String,
        nonce: String,
        ephPublicKey: String,
        protocolVersion: Int,
        appVersion: String
    ): String = "session-hello-v2|$deviceId|$nonce|$ephPublicKey|$protocolVersion|$appVersion"

    fun normalizeGranted(permissions: List<String>): String =
        permissions
            .map { it.trim().lowercase(Locale.US) }
            .filter { it.isNotEmpty() }
            .distinct()
            .sorted()
            .joinToString(",")

    fun sessionAcceptTranscript(
        deviceId: String,
        phoneNonce: String,
        pcNonce: String,
        phoneEphPublicKey: String,
        pcEphPublicKey: String,
        protocolVersion: Int,
        grantedPermissions: List<String>
    ): String =
        "session-accept-v2|$deviceId|$phoneNonce|$pcNonce|$phoneEphPublicKey|$pcEphPublicKey|$protocolVersion|${normalizeGranted(grantedPermissions)}"

    fun sessionKeyTranscript(
        deviceId: String,
        phoneNonce: String,
        pcNonce: String,
        phoneEphPublicKey: String,
        pcEphPublicKey: String,
        protocolVersion: Int,
        grantedPermissions: List<String>
    ): String =
        "session-v2|$deviceId|$phoneNonce|$pcNonce|$phoneEphPublicKey|$pcEphPublicKey|$protocolVersion|${normalizeGranted(grantedPermissions)}"

    fun validateEcPublicKey(publicKeySpki: ByteArray): Boolean {
        return try {
            val key = KeyFactory.getInstance("EC")
                .generatePublic(X509EncodedKeySpec(publicKeySpki))
            if (key !is ECPublicKey) return false
            val params = key.params
            params.curve.field.fieldSize == 256 && params.order.bitLength() == 256
        } catch (_: Exception) {
            false
        }
    }

    fun verifySignature(
        publicKeySpki: ByteArray,
        data: ByteArray,
        signatureBase64: String
    ): Boolean {
        return try {
            val key: PublicKey = KeyFactory.getInstance("EC")
                .generatePublic(X509EncodedKeySpec(publicKeySpki))
            val verifier = Signature.getInstance("SHA256withECDSA")
            verifier.initVerify(key)
            verifier.update(data)
            verifier.verify(base64Decode(signatureBase64))
        } catch (_: Exception) {
            false
        }
    }

    /**
     * P-256 ECDH shared secret hashed with SHA-256. Both platforms hash the raw
     * agreement value (the x coordinate) once, so the result does not depend on
     * a platform KDF.
     */
    fun deriveEcdhSecret(ownPrivate: PrivateKey, otherPublicKeySpki: ByteArray): ByteArray {
        val other = KeyFactory.getInstance("EC")
            .generatePublic(X509EncodedKeySpec(otherPublicKeySpki))
        val agreement = KeyAgreement.getInstance("ECDH")
        agreement.init(ownPrivate)
        agreement.doPhase(other, true)
        return sha256(agreement.generateSecret())
    }

    fun deriveSessionKey(sharedSecret: ByteArray, sessionTranscript: String): ByteArray {
        val mac = Mac.getInstance("HmacSHA256")
        mac.init(SecretKeySpec(sharedSecret, "HmacSHA256"))
        return mac.doFinal(sha256(sessionTranscript))
    }

    fun randomBytes(count: Int): ByteArray {
        val bytes = ByteArray(count)
        random.nextBytes(bytes)
        return bytes
    }

    fun aesGcmEncrypt(
        key: ByteArray,
        nonce: ByteArray,
        plaintext: ByteArray,
        associatedData: ByteArray
    ): Pair<String, String> {
        require(key.size == AES_KEY_BYTES) { "Invalid AES-GCM key length." }
        require(nonce.size == GCM_NONCE_BYTES) { "Invalid AES-GCM nonce length." }
        val cipher = Cipher.getInstance("AES/GCM/NoPadding")
        cipher.init(
            Cipher.ENCRYPT_MODE,
            SecretKeySpec(key, "AES"),
            GCMParameterSpec(GCM_TAG_BYTES * 8, nonce)
        )
        cipher.updateAAD(associatedData)
        val data = cipher.doFinal(plaintext)
        return base64(nonce) to base64(data)
    }

    fun aesGcmDecrypt(
        key: ByteArray,
        ivBase64: String,
        dataBase64: String,
        associatedData: ByteArray
    ): ByteArray {
        val nonce = base64Decode(ivBase64)
        val data = base64Decode(dataBase64)
        require(nonce.size == GCM_NONCE_BYTES) { "Invalid AES-GCM nonce length." }
        require(data.size >= GCM_TAG_BYTES) { "Invalid AES-GCM payload." }
        val cipher = Cipher.getInstance("AES/GCM/NoPadding")
        cipher.init(
            Cipher.DECRYPT_MODE,
            SecretKeySpec(key, "AES"),
            GCMParameterSpec(GCM_TAG_BYTES * 8, nonce)
        )
        cipher.updateAAD(associatedData)
        return cipher.doFinal(data)
    }

    fun base64(bytes: ByteArray): String =
        Base64.encodeToString(bytes, Base64.NO_WRAP)

    fun base64Decode(text: String): ByteArray =
        Base64.decode(text, Base64.DEFAULT)

    fun base64UrlEncode(bytes: ByteArray): String =
        Base64.encodeToString(bytes, Base64.NO_WRAP or Base64.URL_SAFE or Base64.NO_PADDING)

    fun base64UrlDecode(text: String?): ByteArray? {
        if (text.isNullOrBlank()) return null
        return try {
            var standard = text.trim().replace('-', '+').replace('_', '/')
            val remainder = standard.length % 4
            if (remainder != 0) {
                standard += "=".repeat(4 - remainder)
            }
            Base64.decode(standard, Base64.DEFAULT)
        } catch (_: Exception) {
            null
        }
    }
}
