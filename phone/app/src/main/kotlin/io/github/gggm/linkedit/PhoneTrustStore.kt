package io.github.gggm.linkedit

import android.content.Context
import org.json.JSONArray
import org.json.JSONObject

/** One PC this phone has paired with, kept locally in SharedPreferences. */
data class PairedPc(
    val deviceId: String,
    val name: String,
    val publicKey: String,
    val fingerprint: String,
    val host: String,
    val port: Int,
    val pairedAt: Long,
    val lastSeenAt: Long?,
    val permissions: List<String>
) {
    val fingerprintDisplay: String
        get() = TrustCrypto.formatFingerprint(fingerprint, 6).uppercase(java.util.Locale.US)

    val address: String
        get() = "$host:$port"
}

/**
 * Local list of paired PCs. No account and no server: one JSON array in the
 * app's private preferences. Unpairing on the phone forgets the PC here; the
 * PC keeps its own trust list until you unpair the phone there.
 */
class PhoneTrustStore(context: Context) {
    private val prefs =
        context.applicationContext.getSharedPreferences(PREFS, Context.MODE_PRIVATE)
    private val lock = Any()

    fun getAll(): List<PairedPc> = synchronized(lock) {
        load().sortedByDescending { it.lastSeenAt ?: it.pairedAt }
    }

    fun upsert(pc: PairedPc): PairedPc = synchronized(lock) {
        val existing = load().firstOrNull { it.deviceId == pc.deviceId }
        val stored = pc.copy(
            pairedAt = System.currentTimeMillis(),
            lastSeenAt = existing?.lastSeenAt ?: pc.lastSeenAt,
            permissions = sanitize(pc.permissions)
        )
        val list = load().filterNot { it.deviceId == pc.deviceId } + stored
        save(list)
        stored
    }

    fun remove(deviceId: String): Boolean = synchronized(lock) {
        val current = load()
        val next = current.filterNot { it.deviceId == deviceId }
        if (next.size == current.size) return false
        save(next)
        true
    }

    fun touch(deviceId: String, whenMs: Long, permissions: List<String>): PairedPc? =
        synchronized(lock) {
            val current = load()
            val existing = current.firstOrNull { it.deviceId == deviceId } ?: return null
            val updated = existing.copy(
                lastSeenAt = whenMs,
                permissions = sanitize(permissions)
            )
            save(current.map { if (it.deviceId == deviceId) updated else it })
            updated
        }

    private fun sanitize(permissions: List<String>): List<String> =
        permissions
            .map { it.trim().lowercase(java.util.Locale.US) }
            .filter { it in KNOWN_PERMISSIONS }
            .distinct()
            .sorted()

    private fun load(): List<PairedPc> {
        val raw = prefs.getString(KEY, null) ?: return emptyList()
        val result = ArrayList<PairedPc>()
        try {
            val array = JSONArray(raw)
            for (index in 0 until array.length()) {
                val obj = array.optJSONObject(index) ?: continue
                val deviceId = obj.optString("deviceId")
                val publicKey = obj.optString("publicKey")
                if (deviceId.isBlank() || publicKey.isBlank()) continue
                val permissionsArray = obj.optJSONArray("permissions")
                val permissions = ArrayList<String>()
                if (permissionsArray != null) {
                    for (i in 0 until permissionsArray.length()) {
                        val p = permissionsArray.optString(i)
                        if (p.isNotBlank()) permissions.add(p)
                    }
                }
                val lastSeen = if (obj.isNull("lastSeenAt")) null else obj.optLong("lastSeenAt")
                result.add(
                    PairedPc(
                        deviceId = deviceId,
                        name = obj.optString("name").ifBlank { "PC" },
                        publicKey = publicKey,
                        fingerprint = obj.optString("fingerprint"),
                        host = obj.optString("host"),
                        port = obj.optInt("port", 47321),
                        pairedAt = obj.optLong("pairedAt", 0L),
                        lastSeenAt = lastSeen,
                        permissions = sanitize(permissions)
                    )
                )
            }
        } catch (_: Exception) {
            // A damaged list must not crash the app; treat it as empty.
            return emptyList()
        }
        return result
    }

    private fun save(list: List<PairedPc>) {
        val array = JSONArray()
        for (pc in list) {
            val obj = JSONObject()
                .put("deviceId", pc.deviceId)
                .put("name", pc.name)
                .put("publicKey", pc.publicKey)
                .put("fingerprint", pc.fingerprint)
                .put("host", pc.host)
                .put("port", pc.port)
                .put("pairedAt", pc.pairedAt)
                .put("lastSeenAt", pc.lastSeenAt ?: JSONObject.NULL)
            val permissions = JSONArray()
            pc.permissions.forEach { permissions.put(it) }
            obj.put("permissions", permissions)
            array.put(obj)
        }
        prefs.edit().putString(KEY, array.toString()).apply()
    }

    companion object {
        private const val PREFS = "linkedit_trust"
        private const val KEY = "paired_pcs_v1"
        val KNOWN_PERMISSIONS = listOf("files", "clipboard")
    }
}
