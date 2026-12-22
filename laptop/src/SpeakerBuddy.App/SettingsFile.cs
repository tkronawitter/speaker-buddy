using SpeakerBuddy.Core;

namespace SpeakerBuddy.App;

/// <summary>What the program knows about the settings file (#11), one immutable object for tray and talk.</summary>
/// <param name="Path">The file, whether it exists or not.</param>
/// <param name="Settings">The settings that apply at the next show start.</param>
/// <param name="Problems">Lines of the file that are not used.</param>
/// <param name="Unreadable">Why the file cannot be read or is too large; null while it can, or does not exist.</param>
internal sealed record SettingsSnapshot(
    string Path, TalkSettings Settings, IReadOnlyList<SettingsProblem> Problems, string? Unreadable = null)
{
    /// <summary>The defaults, as without a file.</summary>
    public static SettingsSnapshot Defaults(string path) => new(path, TalkSettings.Default, []);

    public static SettingsSnapshot From(string path, byte[] content)
    {
        var parsed = SettingsParser.Parse(content);
        return new SettingsSnapshot(path, parsed.Settings, parsed.Problems);
    }

    /// <summary>What is wrong, one line each, for the log and --check.</summary>
    public IReadOnlyList<string> Report => Unreadable is not null ? [Unreadable] : [.. SettingsText.Problems(Problems)];
}

/// <summary>Size and last write time: the file is read again only when one of them changes.</summary>
internal readonly record struct FileStamp(long Length, DateTime LastWriteUtc);

/// <summary>
/// The file access for the settings. Every call here can block for as long as the folder does not
/// answer, so the tray and talk threads make none of them.
/// </summary>
internal static class SettingsFile
{
    public const int MaxBytes = 64 * 1024;

    /// <summary>settings.ini in the folder that also holds the log's folder.</summary>
    public static string PathNextTo(FileLog log) => Path.Combine(Path.GetDirectoryName(log.Directory)!, "settings.ini");

    /// <summary>Size and time of the file, or null if there is none. Throws if the folder does not say.</summary>
    public static FileStamp? Stamp(string path)
    {
        // Not Exists: it is false for every error too, and an error must not look like a deleted file
        var info = new FileInfo(path);

        // A symbolic link keeps its own size and time when its target is edited. Other reparse points,
        // such as a cloud placeholder, have no link target and count as they are
        if (info.Attributes != (FileAttributes)(-1) && info.Attributes.HasFlag(FileAttributes.ReparsePoint))
        {
            info = info.ResolveLinkTarget(returnFinalTarget: true) as FileInfo ?? info;
        }

        return info.Attributes == (FileAttributes)(-1) ? null : new FileStamp(info.Length, info.LastWriteTimeUtc);
    }

    /// <summary>
    /// The content; it never locks out the program that edits the file. Throws if it cannot be read, an
    /// <see cref="InvalidDataException"/> if it is too large.
    /// </summary>
    public static byte[] Read(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var buffer = new byte[MaxBytes + 1];
        var count = stream.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false);
        return count > MaxBytes ? throw new InvalidDataException("too large") : buffer[..count];
    }

    /// <summary>What to tell the user about a failed <see cref="Read"/> or <see cref="Stamp"/>.</summary>
    /// <param name="lastStay">True when settings read earlier stay in use, false for the defaults.</param>
    public static string Reason(Exception failure, bool lastStay) =>
        failure is InvalidDataException
            ? SettingsText.TooLarge(lastStay, MaxBytes / 1024)
            : SettingsText.Unreadable(lastStay, failure.Message);

    /// <summary>Reads the file once, for the console modes, which have no talk to keep going.</summary>
    public static SettingsSnapshot Load(string path)
    {
        try
        {
            return Stamp(path) is null ? SettingsSnapshot.Defaults(path) : SettingsSnapshot.From(path, Read(path));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return SettingsSnapshot.Defaults(path) with { Unreadable = Reason(e, lastStay: false) };
        }
    }

    /// <summary>Writes the commented template as a new file; throws if there is one already, and leaves it alone.</summary>
    public static void Create(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read);

        // Windows line ends, for any editor
        stream.Write(System.Text.Encoding.UTF8.GetBytes(SettingsText.Template.ReplaceLineEndings("\r\n")));
    }
}
