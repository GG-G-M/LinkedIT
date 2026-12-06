namespace LinkedIT.Transport;

/// <summary>
/// Finds the adb executable without requiring it on PATH. Android Studio's
/// bundled platform-tools is the usual location on Windows.
/// </summary>
public static class AdbLocator
{
    private const string AdbExecutable = "adb.exe";

    public static string Find()
    {
        var sdkPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Android",
            "Sdk",
            "platform-tools",
            AdbExecutable);

        if (File.Exists(sdkPath))
        {
            return sdkPath;
        }

        var onPath = FindOnPath(AdbExecutable);
        if (onPath is not null)
        {
            return onPath;
        }

        // Let the OS resolve it; a missing adb will surface as a clear
        // Win32Exception when the first command runs.
        return AdbExecutable;
    }

    private static string? FindOnPath(string fileName)
    {
        var path = Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrEmpty(path))
        {
            return null;
        }

        foreach (var directory in path.Split(
                     Path.PathSeparator,
                     StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                var candidate = Path.Combine(directory.Trim('"'), fileName);
                if (File.Exists(candidate))
                {
                    return candidate;
                }
            }
            catch (ArgumentException)
            {
                // Malformed PATH entry; skip it.
            }
        }

        return null;
    }
}
