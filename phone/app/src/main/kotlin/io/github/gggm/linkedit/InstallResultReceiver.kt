package io.github.gggm.linkedit

import android.content.BroadcastReceiver
import android.content.Context
import android.content.Intent
import android.content.pm.PackageInstaller
import android.os.Build

/** Outcome the package installer reports back for a self-update session. */
sealed class InstallEvent {
    data object Succeeded : InstallEvent()
    data class Failed(val message: String) : InstallEvent()
}

/** Carries [InstallEvent]s from the receiver to whichever screen is listening. */
object UpdateEvents {
    @Volatile
    var listener: ((InstallEvent) -> Unit)? = null

    fun publish(event: InstallEvent) {
        listener?.invoke(event)
    }
}

/** Receives the result of a PackageInstaller session started by [UpdateManager.installApk]. */
class InstallResultReceiver : BroadcastReceiver() {

    override fun onReceive(context: Context, intent: Intent) {
        if (intent.action != UpdateManager.ACTION_INSTALL_RESULT) return
        val status = intent.getIntExtra(PackageInstaller.EXTRA_STATUS, PackageInstaller.STATUS_FAILURE)
        when (status) {
            PackageInstaller.STATUS_PENDING_USER_ACTION -> {
                val confirm = if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.TIRAMISU) {
                    intent.getParcelableExtra(Intent.EXTRA_INTENT, Intent::class.java)
                } else {
                    @Suppress("DEPRECATION")
                    intent.getParcelableExtra(Intent.EXTRA_INTENT)
                }
                if (confirm != null) {
                    confirm.addFlags(Intent.FLAG_ACTIVITY_NEW_TASK)
                    context.startActivity(confirm)
                } else {
                    UpdateEvents.publish(InstallEvent.Failed("The phone's installer did not show a confirmation screen."))
                }
            }

            PackageInstaller.STATUS_SUCCESS -> UpdateEvents.publish(InstallEvent.Succeeded)

            else -> {
                val detail = intent.getStringExtra(PackageInstaller.EXTRA_STATUS_MESSAGE)
                    ?.takeIf { it.isNotBlank() }
                    ?: statusName(status)
                UpdateEvents.publish(InstallEvent.Failed("Install failed: $detail"))
            }
        }
    }

    private fun statusName(status: Int): String = when (status) {
        PackageInstaller.STATUS_FAILURE_ABORTED -> "the install was cancelled"
        PackageInstaller.STATUS_FAILURE_BLOCKED -> "the install was blocked"
        PackageInstaller.STATUS_FAILURE_CONFLICT -> "the package conflicts with the installed app"
        PackageInstaller.STATUS_FAILURE_INCOMPATIBLE -> "the update is incompatible with this device"
        PackageInstaller.STATUS_FAILURE_INVALID -> "the update file is invalid"
        PackageInstaller.STATUS_FAILURE_STORAGE -> "the phone is out of storage"
        else -> "unknown error (status $status)"
    }
}
