using System.IO;

namespace LinkedIT.Core;

/// <summary>One drive shown under "This PC".</summary>
public sealed record DriveRow(
    string Name,
    string RootPath,
    string Letter,
    string Detail,
    bool IsReady);

/// <summary>
/// Lists every drive Windows reports through <see cref="DriveInfo"/> with a
/// friendly label, its drive letter, and free/total space. The formatting
/// helpers are pure so they can be tested without touching a disk.
/// </summary>
public static class DriveCatalog
{
    public const string ThisPcLabel = "This PC";
    public const string DriveGlyph = "\uEDA2";

    public static IReadOnlyList<DriveRow> ListDrives()
    {
        var rows = new List<DriveRow>();

        DriveInfo[] drives;
        try
        {
            drives = DriveInfo.GetDrives();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return rows;
        }

        foreach (var drive in drives)
        {
            try
            {
                var letter = FormatLetter(drive.Name);
                var ready = drive.IsReady;
                var name = FormatName(drive.VolumeLabel, drive.Name, drive.DriveType.ToString());
                var detail = FormatSpace(
                    ready ? drive.AvailableFreeSpace : 0,
                    ready ? drive.TotalSize : 0);
                rows.Add(new DriveRow(name, drive.Name, letter, detail, ready));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
            {
                // A drive that disappeared or cannot be queried should not hide the rest.
            }
        }

        return rows
            .OrderBy(row => row.RootPath, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>Returns "C:" for a root path such as "C:\".</summary>
    public static string FormatLetter(string? rootPath)
    {
        var trimmed = (rootPath ?? string.Empty).Trim();
        if (trimmed.Length == 0)
        {
            return string.Empty;
        }

        var withoutSlash = trimmed.TrimEnd('\\', '/');
        return withoutSlash.Length == 0 ? trimmed : withoutSlash;
    }

    /// <summary>
    /// Builds "Volume Label (C:)" or "Local Disk (C:)" for an unlabelled drive.
    /// </summary>
    public static string FormatName(string? volumeLabel, string? rootPath, string? driveType = null)
    {
        var letter = FormatLetter(rootPath);
        var kind = driveType switch
        {
            "Removable" => "Removable Disk",
            "Network" => "Network Drive",
            "CDRom" => "CD Drive",
            _ => "Local Disk"
        };

        return string.IsNullOrWhiteSpace(volumeLabel)
            ? $"{kind} ({letter})"
            : $"{volumeLabel.Trim()} ({letter})";
    }

    /// <summary>Builds "66.1 GB free of 475.8 GB" or "Not ready".</summary>
    public static string FormatSpace(long freeBytes, long totalBytes)
    {
        if (totalBytes <= 0)
        {
            return "Not ready";
        }

        var free = Math.Clamp(freeBytes, 0, totalBytes);
        return $"{FormatBytes(free)} free of {FormatBytes(totalBytes)}";
    }

    public static string FormatBytes(long bytes)
    {
        if (bytes < 1024)
        {
            return $"{bytes} B";
        }

        if (bytes < 1024L * 1024)
        {
            return $"{bytes / 1024.0:0.#} KB";
        }

        if (bytes < 1024L * 1024 * 1024)
        {
            return $"{bytes / (1024.0 * 1024):0.#} MB";
        }

        return $"{bytes / (1024.0 * 1024 * 1024):0.#} GB";
    }
}
