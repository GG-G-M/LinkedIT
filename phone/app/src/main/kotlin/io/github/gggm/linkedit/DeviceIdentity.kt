package io.github.gggm.linkedit

import android.content.Context
import android.os.Build
import android.security.keystore.KeyGenParameterSpec
import android.security.keystore.KeyProperties
import java.security.KeyPairGenerator
import java.security.KeyStore
import java.security.PrivateKey
import java.security.Signature
import java.security.spec.ECGenParameterSpec

/**
 * The phone's long-lived P-256 identity. The private key lives in Android
 * Keystore (hardware-backed where the phone provides it) and is never written
 * to application storage. Signatures are SHA-256 ECDSA in DER form.
 */
class DeviceIdentity private constructor(
    val name: String,
    val model: String,
    val platform: String,
    val publicKeySpki: ByteArray,
    private val privateKey: PrivateKey
) {
    val publicKeyBase64: String = TrustCrypto.base64(publicKeySpki)
    val fingerprint: String = TrustCrypto.fingerprint(publicKeySpki)
    val deviceId: String = TrustCrypto.deviceId("phone", publicKeySpki)
    val fingerprintDisplay: String =
        TrustCrypto.formatFingerprint(fingerprint, 6).uppercase(java.util.Locale.US)

    fun sign(data: ByteArray): String {
        val signature = Signature.getInstance("SHA256withECDSA")
        signature.initSign(privateKey)
        signature.update(data)
        return TrustCrypto.base64(signature.sign())
    }

    fun signText(text: String): String = sign(text.toByteArray(Charsets.UTF_8))

    companion object {
        private const val KEYSTORE = "AndroidKeyStore"
        private const val ALIAS = "linkedit_identity_p256"

        fun loadOrCreate(context: Context): DeviceIdentity {
            val keyStore = KeyStore.getInstance(KEYSTORE).apply { load(null) }
            var privateKey: PrivateKey? = null
            var publicKeySpki: ByteArray? = null

            if (keyStore.containsAlias(ALIAS)) {
                val entry = try {
                    keyStore.getEntry(ALIAS, null) as? KeyStore.PrivateKeyEntry
                } catch (_: Exception) {
                    null
                }
                if (entry != null) {
                    privateKey = entry.privateKey
                    publicKeySpki = entry.certificate.publicKey.encoded
                } else {
                    keyStore.deleteEntry(ALIAS)
                }
            }

            if (privateKey == null || publicKeySpki == null || publicKeySpki.isEmpty()) {
                val pair = generate()
                privateKey = pair.private
                publicKeySpki = pair.public.encoded
            }

            val model = Build.MODEL?.takeIf { it.isNotBlank() } ?: "Android phone"
            val platform = "Android ${Build.VERSION.RELEASE}"
            return DeviceIdentity(model, model, platform, publicKeySpki, privateKey)
        }

        private fun generate(): java.security.KeyPair {
            val generator =
                KeyPairGenerator.getInstance(KeyProperties.KEY_ALGORITHM_EC, KEYSTORE)
            val spec = KeyGenParameterSpec.Builder(
                ALIAS,
                KeyProperties.PURPOSE_SIGN or KeyProperties.PURPOSE_VERIFY
            )
                .setAlgorithmParameterSpec(ECGenParameterSpec("secp256r1"))
                .setDigests(KeyProperties.DIGEST_SHA256)
                .setUserAuthenticationRequired(false)
                .build()
            generator.initialize(spec)
            return generator.generateKeyPair()
        }
    }
}
