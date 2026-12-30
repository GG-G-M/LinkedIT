import android.content.ClipData;
import android.content.ClipboardManager;
import android.content.Context;
import android.content.ContextWrapper;
import android.os.Handler;
import android.os.Looper;
import android.util.Base64;

import java.io.ByteArrayOutputStream;
import java.io.File;
import java.io.FileInputStream;
import java.lang.reflect.Constructor;

/**
 * LinkedIT clipboard bridge, run on the phone through adb:
 *   app_process /system/bin ClipboardBridge set <utf8-text-file>
 *   app_process /system/bin ClipboardBridge get
 *
 * Runs as the adb shell user (uid 2000). The adb shell package owns the
 * READ_CLIPBOARD_IN_BACKGROUND / WRITE_CLIPBOARD app-ops on most phones, so
 * writing PC -> phone works without installing an APK or changing the keyboard.
 * Android 10+ still blocks background reads, so "get" returns DENIED unless the
 * phone allows it.
 */
public class ClipboardBridge {
    private static ClipboardManager open() throws Exception {
        Looper.prepareMainLooper();

        Class<?> activityThread = Class.forName("android.app.ActivityThread");
        Object thread = activityThread.getMethod("systemMain").invoke(null);
        Context system = (Context) activityThread.getMethod("getSystemContext").invoke(thread);

        final String pkg = "com.android.shell";
        Context base = system.createPackageContext(pkg, Context.CONTEXT_IGNORE_SECURITY);
        Context shell = new ContextWrapper(base) {
            @Override public String getOpPackageName() { return pkg; }
            @Override public String getPackageName() { return pkg; }
            @Override public String getAttributionTag() { return null; }
        };

        @SuppressWarnings("unchecked")
        Constructor<ClipboardManager> ctor = (Constructor<ClipboardManager>)
                ClipboardManager.class.getDeclaredConstructor(Context.class, Handler.class);
        ctor.setAccessible(true);
        return ctor.newInstance(shell, new Handler(Looper.getMainLooper()));
    }

    public static void main(String[] args) {
        if (args.length < 1) {
            System.out.println("ERR usage: ClipboardBridge set <file> | get");
            return;
        }

        try {
            ClipboardManager cm = open();

            if (args[0].equals("set")) {
                if (args.length < 2) {
                    System.out.println("ERR usage: ClipboardBridge set <file>");
                    return;
                }
                String text = new String(readAll(new File(args[1])), "UTF-8");
                cm.setPrimaryClip(ClipData.newPlainText("LinkedIT", text));
                System.out.println("OK");
            } else if (args[0].equals("get")) {
                ClipData clip = cm.getPrimaryClip();
                if (clip == null || clip.getItemCount() == 0) {
                    System.out.println("DENIED");
                    return;
                }

                CharSequence seq = clip.getItemAt(0).getText();
                if (seq == null) {
                    seq = clip.getItemAt(0).coerceToText(null);
                }

                String text = seq == null ? "" : seq.toString();
                String encoded = Base64.encodeToString(text.getBytes("UTF-8"), Base64.NO_WRAP);
                System.out.println("OK " + encoded);
            } else {
                System.out.println("ERR unknown mode: " + args[0]);
            }
        } catch (Throwable t) {
            System.out.println("ERR " + t.getClass().getSimpleName() + ": " + t.getMessage());
        }
    }

    private static byte[] readAll(File file) throws Exception {
        FileInputStream in = new FileInputStream(file);
        try {
            ByteArrayOutputStream out = new ByteArrayOutputStream();
            byte[] buffer = new byte[8192];
            int read;
            while ((read = in.read(buffer)) > 0) {
                out.write(buffer, 0, read);
            }
            return out.toByteArray();
        } finally {
            in.close();
        }
    }
}
