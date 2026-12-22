using System.Buffers;
using System.Diagnostics.CodeAnalysis;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace SpeakerBuddy.Core;

/// <summary>A line of the serial protocol, version 1 (requirement S-02, docs/protocol.md).</summary>
public abstract record ProtocolLine;

/// <summary>Timer to laptop: elapsed time and whether the clock runs.</summary>
/// <param name="Seconds">Elapsed time <c>t</c> on the timer.</param>
/// <param name="Run">True while the clock runs.</param>
/// <param name="AutoStart">
/// Field <c>auto</c>: true while the timer would obey a start line; null when the field is absent or
/// not a boolean (firmware without auto-start).
/// </param>
/// <param name="Brightness">
/// Field <c>br</c>: display brightness in percent; null when the field is absent or no percentage
/// (firmware without the brightness line).
/// </param>
public sealed record TimerStatusLine(int Seconds, bool Run, bool? AutoStart = null, int? Brightness = null)
    : ProtocolLine;

/// <summary>Laptop to timer: background colour and deviation (null hides the deviation line).</summary>
public sealed record StateLine(string Color, int? Deviation) : ProtocolLine;

/// <summary>Laptop to timer: planned talk length in seconds, or null for "unknown, clear it".</summary>
public sealed record LengthLine(int? LengthSeconds) : ProtocolLine;

/// <summary>Laptop to timer: the slide show has ended.</summary>
public sealed record EndedLine : ProtocolLine;

/// <summary>Laptop to timer: start the clock; the timer decides whether it obeys.</summary>
public sealed record StartLine : ProtocolLine;

/// <summary>Laptop to timer: display brightness in percent; the timer keeps it (#9).</summary>
public sealed record BrightnessLine(int Percent) : ProtocolLine;

/// <summary>Timer to laptop: the firmware version (git describe of the build), sent now and then.</summary>
public sealed record FirmwareLine(string Version) : ProtocolLine;

/// <summary>
/// Serializes the lines the laptop sends (length, state, ended, start, brightness) and parses the lines it
/// receives (status, firmware). Lines carry no terminator here.
/// </summary>
public static partial class Protocol
{
    public const int Version = 1;

    /// <summary>Maximum line length in bytes, including the <c>\n</c> terminator.</summary>
    public const int MaxLineBytes = 128;

    /// <summary>The brightness range the timer accepts, in percent, and what it starts with (#9).</summary>
    public const int MinBrightness = 30;
    public const int MaxBrightness = 100;
    public const int DefaultBrightness = 80;

    private const string EndedState = "ended";

    private const string StartCommand = "start";

    // Exactly one of these fields identifies the line type.
    private static readonly string[] Discriminators = ["t", "c", "L", "state", "fw", "cmd", "B"];

    [GeneratedRegex("^#[0-9A-Fa-f]{6}$", RegexOptions.CultureInvariant)]
    private static partial Regex HexColor();

    // Characters the timer leaves in a version; it replaces anything else with '_' (line.c)
    [GeneratedRegex("^[0-9A-Za-z._+-]{1,40}$", RegexOptions.CultureInvariant)]
    private static partial Regex FirmwareVersion();

    /// <summary>Serializes a line to compact JSON without terminator.</summary>
    /// <exception cref="ArgumentException">The line holds a value the protocol does not allow.</exception>
    public static string Serialize(ProtocolLine line)
    {
        ArgumentNullException.ThrowIfNull(line);

        var buffer = new ArrayBufferWriter<byte>(MaxLineBytes);
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteNumber("v", Version);
            switch (line)
            {
                case StateLine state:
                    if (state.Color is null || !HexColor().IsMatch(state.Color))
                    {
                        throw new ArgumentException($"Colour must be #RRGGBB, got '{state.Color}'.", nameof(line));
                    }

                    writer.WriteString("c", state.Color);
                    if (state.Deviation is int deviation)
                    {
                        writer.WriteNumber("d", deviation);
                    }
                    else
                    {
                        writer.WriteNull("d");
                    }

                    break;
                case LengthLine length:
                    if (length.LengthSeconds is int seconds)
                    {
                        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(seconds, nameof(line));
                        writer.WriteNumber("L", seconds);
                    }
                    else
                    {
                        writer.WriteNull("L");
                    }

                    break;
                case EndedLine:
                    writer.WriteString("state", EndedState);
                    break;
                case StartLine:
                    writer.WriteString("cmd", StartCommand);
                    break;
                case BrightnessLine brightness:
                    ArgumentOutOfRangeException.ThrowIfLessThan(brightness.Percent, MinBrightness, nameof(line));
                    ArgumentOutOfRangeException.ThrowIfGreaterThan(brightness.Percent, MaxBrightness, nameof(line));
                    writer.WriteNumber("B", brightness.Percent);
                    break;
                default:
                    // Status and firmware lines travel only from the timer to the laptop; any other
                    // type needs its own arm above
                    throw new ArgumentException($"The laptop does not send {line.GetType().Name}.", nameof(line));
            }

            writer.WriteEndObject();
        }

        if (buffer.WrittenCount + 1 > MaxLineBytes)
        {
            throw new InvalidOperationException($"Serialized line exceeds {MaxLineBytes} bytes.");
        }

        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    /// <summary>
    /// Parses one received line (without <c>\n</c>; a trailing <c>\r</c> is accepted). Returns
    /// false for lines that are too long, broken, of another version or of no known type.
    /// </summary>
    public static bool TryParse(string line, [NotNullWhen(true)] out ProtocolLine? result)
    {
        result = null;
        if (line is null || Encoding.UTF8.GetByteCount(line) + 1 > MaxLineBytes)
        {
            return false;
        }

        if (line.EndsWith('\r'))
        {
            line = line[..^1];
        }

        // Lines are flat and carry no escapes (docs/protocol.md); outside strings a backslash is
        // invalid JSON anyway, so any backslash drops the line, as on the timer.
        if (line.Contains('\\'))
        {
            return false;
        }

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(line);
        }
        catch (Exception e) when (e is JsonException or ArgumentException)
        {
            return false;
        }

        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !IsFlatWithUniqueNames(root)
                || !TryGetInt(root, "v", out var version)
                || version != Version)
            {
                return false;
            }

            var present = Discriminators.Where(name => root.TryGetProperty(name, out _)).ToList();
            if (present.Count != 1)
            {
                return false;
            }

            // The laptop only receives status and firmware lines; a laptop-to-timer type or one
            // added later without its own arm is dropped, never thrown
            result = present[0] switch
            {
                "t" => ParseStatus(root),
                "fw" => ParseFirmware(root),
                _ => null,
            };
            return result is not null;
        }
    }

    private static TimerStatusLine? ParseStatus(JsonElement root)
    {
        if (!TryGetInt(root, "t", out var seconds) || seconds < 0
            || !root.TryGetProperty("run", out var run)
            || run.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
        {
            return null;
        }

        // auto is optional (older firmware omits it); a value of another type counts as absent and
        // never drops the status line
        bool? autoStart = null;
        if (root.TryGetProperty("auto", out var auto)
            && auto.ValueKind is JsonValueKind.True or JsonValueKind.False)
        {
            autoStart = auto.GetBoolean();
        }

        // br is optional in the same way. Wider than the range the laptop sends, so firmware with a lower
        // minimum still counts as one that knows the brightness line
        int? brightness = TryGetInt(root, "br", out var percent) && percent is >= 1 and <= 100 ? percent : null;

        return new TimerStatusLine(seconds, run.GetBoolean(), autoStart, brightness);
    }

    private static FirmwareLine? ParseFirmware(JsonElement root)
    {
        if (!root.TryGetProperty("fw", out var version))
        {
            return null;
        }

        return version.ValueKind == JsonValueKind.String && FirmwareVersion().IsMatch(version.GetString()!)
            ? new FirmwareLine(version.GetString()!)
            : null;
    }

    private static bool IsFlatWithUniqueNames(JsonElement root)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var property in root.EnumerateObject())
        {
            if (!names.Add(property.Name)
                || property.Value.ValueKind is JsonValueKind.Object or JsonValueKind.Array)
            {
                return false;
            }
        }

        return true;
    }

    // TryGetInt32 rejects fractions and exponents such as 1.0 or 1e0, so only plain integers pass.
    private static bool TryGetInt(JsonElement root, string name, out int value)
    {
        value = 0;
        return root.TryGetProperty(name, out var element)
            && element.ValueKind == JsonValueKind.Number
            && element.TryGetInt32(out value);
    }
}
