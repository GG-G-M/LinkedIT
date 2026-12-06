package io.github.gggm.linkedit

import android.os.Bundle
import android.widget.TextView
import androidx.appcompat.app.AppCompatActivity

/**
 * Phase-1 shell. Nothing is wired up yet — this screen exists so the APK
 * builds and the transport has somewhere to land.
 */
class MainActivity : AppCompatActivity() {

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)

        val label = TextView(this).apply {
            text = "LinkedIT\n\nPhone shell — not wired up yet."
            textSize = 18f
            setPadding(64, 160, 64, 64)
        }

        setContentView(label)
    }
}
