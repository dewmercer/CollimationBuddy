// windows/CollimationBuddy.Core/FrameRecording.cs
// Purpose:
//   Recording camera frames to a folder and reading such a folder back (port of FrameRecording.swift):
//   recording.json, frames.jsonl (one RecordedFrame per line) and frame-00001.png (8-bit gray) files, in the
//   same layout and JSON the Swift app writes (dates are ISO 8601).
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace CollimationBuddy.Core;

/// <summary>
/// Reads and writes dates as Swift's <c>.iso8601</c> strategy does: <c>2026-11-30T21:15:03Z</c>, truncated to whole seconds
/// when written. Reading also accepts fractional seconds and a numeric zone offset (<c>+01:00</c> or <c>+0100</c>), as Swift does.
/// </summary>
public sealed class Iso8601DateJsonConverter : JsonConverter<DateTimeOffset>
{
    /// <summary>The formats accepted when reading (zone is <c>Z</c> or <c>+hh:mm</c>).</summary>
    private static readonly string[] Formats = { "yyyy-MM-dd'T'HH:mm:ssK", "yyyy-MM-dd'T'HH:mm:ss.FFFFFFFK" };

    /// <summary>A zone offset written without a colon (<c>+0100</c>), which gets one inserted before parsing.</summary>
    private static readonly Regex CompactOffset = new(@"([+-]\d\d)(\d\d)$", RegexOptions.Compiled, TimeSpan.FromSeconds(1));

    /// <summary>Reads an ISO 8601 date string.</summary>
    /// <param name="reader">The reader, positioned at a string.</param>
    /// <param name="typeToConvert">Ignored.</param>
    /// <param name="options">Ignored.</param>
    /// <returns>The instant.</returns>
    /// <exception cref="JsonException">When the token is not a string in a supported ISO 8601 form.</exception>
    public override DateTimeOffset Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType != JsonTokenType.String) throw new JsonException("A date must be an ISO 8601 string.");
        string text = reader.GetString() ?? "";
        text = CompactOffset.Replace(text, "$1:$2");
        if (!DateTimeOffset.TryParseExact(text, Formats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var value))
            throw new JsonException("Invalid ISO 8601 date.");
        return value;
    }

    /// <summary>Writes the date in UTC, truncated to whole seconds.</summary>
    /// <param name="writer">The writer.</param>
    /// <param name="value">The instant.</param>
    /// <param name="options">Ignored.</param>
    public override void Write(Utf8JsonWriter writer, DateTimeOffset value, JsonSerializerOptions options)
    {
        long seconds = (long)Math.Floor((value.ToUniversalTime() - DateTimeOffset.UnixEpoch).TotalSeconds);
        writer.WriteStringValue(DateTimeOffset.UnixEpoch.AddSeconds(seconds).ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture));
    }
}

/// <summary>What was going on when a frame was recorded. One JSON line of frames.jsonl; keys are written in sorted order like Swift's.</summary>
public sealed record RecordedFrame
{
    /// <summary>Backing store of <see cref="CameraSettings"/>; never null.</summary>
    private CameraSettings cameraSettings = CameraSettings.Default;

    /// <summary>Backing store of <see cref="File"/>; never null.</summary>
    private string file = "";

    /// <summary>Backing store of <see cref="Result"/>; never null.</summary>
    private AnalysisResult result = null!;

    /// <summary>Creates a record.</summary>
    /// <param name="index">1-based frame number.</param>
    /// <param name="time">Seconds since the recording started.</param>
    /// <param name="file">The image file name inside the folder.</param>
    /// <param name="analysisMode">The mode the app analysed the frame in.</param>
    /// <param name="cameraSettings">The camera settings in use.</param>
    /// <param name="result">The analysis the app made at the time.</param>
    /// <exception cref="ArgumentNullException">When <paramref name="file"/>, <paramref name="cameraSettings"/> or <paramref name="result"/> is null.</exception>
    public RecordedFrame(int index, double time, string file, AnalysisMode analysisMode, CameraSettings cameraSettings, AnalysisResult result)
    {
        Index = index;
        Time = time;
        File = file;
        AnalysisMode = analysisMode;
        CameraSettings = cameraSettings;
        Result = result;
    }

    /// <summary>Used by the JSON reader, which then sets every property (so a missing or null required value is rejected, as Swift does).</summary>
    [JsonConstructor]
    private RecordedFrame() { }

    /// <summary>The mode the app analysed the frame in.</summary>
    [JsonRequired]
    public AnalysisMode AnalysisMode { get; init; }

    /// <summary>The camera settings in use.</summary>
    /// <exception cref="ArgumentNullException">When set to null (also when JSON has null).</exception>
    [JsonRequired]
    public CameraSettings CameraSettings
    {
        get => cameraSettings;
        init => cameraSettings = value ?? throw new ArgumentNullException(nameof(value));
    }

    /// <summary>The image file name inside the recording folder, for example <c>frame-00001.png</c>.</summary>
    /// <exception cref="ArgumentNullException">When set to null (also when JSON has null).</exception>
    [JsonRequired]
    public string File
    {
        get => file;
        init => file = value ?? throw new ArgumentNullException(nameof(value));
    }

    /// <summary>1-based frame number.</summary>
    [JsonRequired]
    public int Index { get; init; }

    /// <summary>The analysis the app made at the time (for comparison after tuning).</summary>
    /// <exception cref="ArgumentNullException">When set to null (also when JSON has null).</exception>
    [JsonRequired]
    public AnalysisResult Result
    {
        get => result;
        init => result = value ?? throw new ArgumentNullException(nameof(value));
    }

    /// <summary>Seconds since the recording started.</summary>
    [JsonRequired]
    public double Time { get; init; }
}

/// <summary>Describes a recording (<c>recording.json</c> in its folder). Dates are ISO 8601.</summary>
public sealed record RecordingInfo
{
    /// <summary>Backing store of <see cref="AppVersion"/>; never null.</summary>
    private string appVersion = "";

    /// <summary>Backing store of <see cref="Device"/>; never null.</summary>
    private string device = "";

    /// <summary>Creates the description.</summary>
    /// <param name="appVersion">The app version that recorded.</param>
    /// <param name="device">The device name.</param>
    /// <param name="observingMode">Night or day.</param>
    /// <param name="usesSimulatedStar">Whether the frames came from the simulator.</param>
    /// <param name="started">When recording began; null means now.</param>
    /// <exception cref="ArgumentNullException">When <paramref name="appVersion"/> or <paramref name="device"/> is null.</exception>
    public RecordingInfo(string appVersion, string device, ObservingMode observingMode, bool usesSimulatedStar, DateTimeOffset? started = null)
    {
        AppVersion = appVersion;
        Device = device;
        ObservingMode = observingMode;
        UsesSimulatedStar = usesSimulatedStar;
        Started = started ?? DateTimeOffset.UtcNow;
    }

    /// <summary>Used by the JSON reader, which then sets every property (so a missing or null required value is rejected, as Swift does).</summary>
    [JsonConstructor]
    private RecordingInfo() { }

    /// <summary>The app version that recorded.</summary>
    /// <exception cref="ArgumentNullException">When set to null (also when JSON has null).</exception>
    [JsonRequired]
    public string AppVersion
    {
        get => appVersion;
        init => appVersion = value ?? throw new ArgumentNullException(nameof(value));
    }

    /// <summary>The device name.</summary>
    /// <exception cref="ArgumentNullException">When set to null (also when JSON has null).</exception>
    [JsonRequired]
    public string Device
    {
        get => device;
        init => device = value ?? throw new ArgumentNullException(nameof(value));
    }

    /// <summary>Night or day.</summary>
    [JsonRequired]
    public ObservingMode ObservingMode { get; init; }

    /// <summary>When recording began (whole seconds when written).</summary>
    [JsonRequired]
    [JsonConverter(typeof(Iso8601DateJsonConverter))]
    public DateTimeOffset Started { get; init; }

    /// <summary>Whether the frames came from the simulator rather than a camera.</summary>
    [JsonRequired]
    public bool UsesSimulatedStar { get; init; }
}

/// <summary>One frame read from a recording: what the app recorded and the decoded image.</summary>
/// <param name="Record">The record line.</param>
/// <param name="Image">The decoded picture.</param>
public sealed record LoadedFrame(RecordedFrame Record, LumaImage Image);

/// <summary>
/// What <see cref="FrameRecording.Load"/> found. Loading never throws for bad data: a problem with the folder or
/// frames file is in <see cref="Error"/>; a problem with one frame or with recording.json is a line in
/// <see cref="Warnings"/> and every good frame is still returned. (Swift throws and returns nothing.)
/// </summary>
public sealed class RecordingLoadResult
{
    /// <summary>Creates a result.</summary>
    /// <param name="info">The description, or null when recording.json was missing or unreadable.</param>
    /// <param name="frames">The frames that could be read.</param>
    /// <param name="warnings">What was skipped and why.</param>
    /// <param name="error">Why nothing could be loaded, or null.</param>
    public RecordingLoadResult(RecordingInfo? info, IReadOnlyList<LoadedFrame> frames, IReadOnlyList<string> warnings, string? error)
    {
        Info = info;
        Frames = frames;
        Warnings = warnings;
        Error = error;
    }

    /// <summary>The description, or null when recording.json was missing, unreadable or from a newer build.</summary>
    public RecordingInfo? Info { get; }

    /// <summary>The frames that could be read, in file order.</summary>
    public IReadOnlyList<LoadedFrame> Frames { get; }

    /// <summary>One line for each thing skipped (damaged or truncated lines, missing or undecodable pictures, unreadable recording.json).</summary>
    public IReadOnlyList<string> Warnings { get; }

    /// <summary>Why the folder could not be read at all (no such folder, no readable frames.jsonl), or null.</summary>
    public string? Error { get; }
}

/// <summary>
/// A folder of camera frames for tuning the analysis on real telescopes:
/// <c>recording.json</c>, <c>frames.jsonl</c> (one <see cref="RecordedFrame"/> per line) and <c>frame-00001.png</c> (8-bit gray).
/// </summary>
public static class FrameRecording
{
    /// <summary>File name of the description.</summary>
    public const string InfoFile = "recording.json";

    /// <summary>File name of the frame list.</summary>
    public const string FramesFile = "frames.jsonl";

    /// <summary>The largest picture file read, in bytes; bigger files are skipped with a warning.</summary>
    private const long MaxPngBytes = 256L * 1024 * 1024;

    /// <summary>Options for reading and writing both JSON files (Swift shapes; recording.json dates are ISO 8601 via the property).</summary>
    internal static JsonSerializerOptions Options => SwiftJson.Options;

    /// <summary>The folder name for a recording started at a date: <c>"2026-11-30 21.15.03"</c> (dots because Windows forbids colons).</summary>
    /// <param name="date">The start time.</param>
    /// <param name="zone">The time zone to show; null means the machine's local zone, as Swift's DateFormatter does.</param>
    /// <returns>The name, with invariant digits.</returns>
    public static string FolderName(DateTimeOffset date, TimeZoneInfo? zone = null) =>
        TimeZoneInfo.ConvertTime(date, zone ?? TimeZoneInfo.Local).ToString("yyyy-MM-dd HH.mm.ss", CultureInfo.InvariantCulture);

    /// <summary>Reads a recording folder.</summary>
    /// <param name="folder">The folder holding recording.json, frames.jsonl and the pictures.</param>
    /// <returns>Everything readable; see <see cref="RecordingLoadResult"/>. Never throws for a missing, empty, corrupt, truncated or unreadable folder.</returns>
    /// <exception cref="ArgumentNullException">When <paramref name="folder"/> is null.</exception>
    public static RecordingLoadResult Load(string folder)
    {
        ArgumentNullException.ThrowIfNull(folder);
        var warnings = new List<string>();
        var frames = new List<LoadedFrame>();
        if (!Directory.Exists(folder)) return new RecordingLoadResult(null, frames, warnings, $"Recording folder not found: {folder}");

        RecordingInfo? info = null;
        var infoPath = Path.Combine(folder, InfoFile);
        if (File.Exists(infoPath))
        {
            try { info = JsonSerializer.Deserialize<RecordingInfo>(File.ReadAllBytes(infoPath), Options); }
            catch (Exception e) when (IsReadProblem(e)) { warnings.Add($"{InfoFile} could not be read: {e.Message}"); }
            if (info is null && warnings.Count == 0) warnings.Add($"{InfoFile} is empty.");
        }

        byte[] lines;
        try { lines = File.ReadAllBytes(Path.Combine(folder, FramesFile)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return new RecordingLoadResult(info, frames, warnings, $"{FramesFile} could not be read: {e.Message}");
        }

        int lineNumber = 0, start = 0;
        while (start < lines.Length)
        {
            int end = Array.IndexOf(lines, (byte)'\n', start);
            if (end < 0) end = lines.Length;
            lineNumber++;
            var line = lines.AsSpan(start, end - start);
            start = end + 1;
            if (!line.IsEmpty && line[^1] == (byte)'\r') line = line[..^1];
            if (line.IsEmpty) continue;
            RecordedFrame? record;
            try { record = JsonSerializer.Deserialize<RecordedFrame>(line, Options); }
            catch (Exception e) when (IsReadProblem(e))
            {
                warnings.Add($"{FramesFile} line {lineNumber} skipped: {e.Message}");
                continue;
            }
            if (record is null) { warnings.Add($"{FramesFile} line {lineNumber} skipped: not a frame."); continue; }
            var image = LoadImage(folder, record, warnings);
            if (image is not null) frames.Add(new LoadedFrame(record, image));
        }
        return new RecordingLoadResult(info, frames, warnings, null);
    }

    /// <summary>Reads a frame's picture, noting why when it cannot.</summary>
    /// <param name="folder">The recording folder.</param>
    /// <param name="record">The frame record.</param>
    /// <param name="warnings">Receives a line when the picture is skipped.</param>
    /// <returns>The image, or null when the file name is not a plain file name, the file is missing, unreadable, too big or not a gray PNG.</returns>
    private static LumaImage? LoadImage(string folder, RecordedFrame record, List<string> warnings)
    {
        // A record may only name a file inside the folder.
        if (record.File.Length == 0 || record.File != Path.GetFileName(record.File) || record.File.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
        {
            warnings.Add($"Frame {record.Index} skipped: '{record.File}' is not a file name inside the folder.");
            return null;
        }
        var path = Path.Combine(folder, record.File);
        try
        {
            var length = new FileInfo(path).Length;
            if (length > MaxPngBytes) { warnings.Add($"Frame {record.Index} skipped: {record.File} is too large."); return null; }
            var image = Png.DecodeGray8(File.ReadAllBytes(path));
            if (image is null) warnings.Add($"Frame {record.Index} skipped: {record.File} is not a readable 8-bit gray PNG.");
            return image;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            warnings.Add($"Frame {record.Index} skipped: {record.File} could not be read ({e.Message}).");
            return null;
        }
    }

    /// <summary>Whether an exception from the JSON reader means "this data is damaged or from a build this one does not know".</summary>
    /// <param name="e">The exception.</param>
    /// <returns>True for JSON, argument, format, invalid-operation, not-supported and I/O problems.</returns>
    internal static bool IsReadProblem(Exception e) =>
        e is JsonException or ArgumentException or FormatException or InvalidOperationException or NotSupportedException
            or IOException or UnauthorizedAccessException;
}

/// <summary>
/// Writes a recording in the background, one frame at a time, in a folder named for the start time.
/// Pictures and lines are written by one worker in order, so frames.jsonl never lists a picture that is not on disk;
/// disk failures while writing are counted in <see cref="FailedWrites"/> and do not stop the recording.
/// </summary>
public sealed class FrameRecorder
{
    /// <summary>The most frames a recording holds.</summary>
    public const int MaxFrames = 600;

    /// <summary>Recording is capped to this rate; more frames add little for tuning. Positive.</summary>
    public const double MaxFramesPerSecond = 3.0;

    /// <summary>When this recorder was created; frame times count from here.</summary>
    private readonly DateTimeOffset started = DateTimeOffset.UtcNow;

    /// <summary>When the last frame was accepted; null before the first.</summary>
    private DateTimeOffset? lastFrame;

    /// <summary>The tail of the chain of queued writes.</summary>
    private Task queue = Task.CompletedTask;

    /// <summary>Guards <see cref="queue"/>.</summary>
    private readonly object queueGate = new();

    /// <summary>Count of writes that failed; read and written with Interlocked.</summary>
    private int failedWrites;

    /// <summary>Creates <c>&lt;parent&gt;/&lt;date&gt;/</c> and writes <c>recording.json</c> and an empty frames.jsonl.
    /// Unlike Swift, a folder that already exists (two recordings in one second) is never reused: " (2)", " (3)" ... is added.</summary>
    /// <param name="parent">The folder to create the recording folder in; created when missing.</param>
    /// <param name="info">The description; its start time names the folder.</param>
    /// <param name="zone">The zone for the folder name; null means the local zone.</param>
    /// <exception cref="ArgumentNullException">When <paramref name="parent"/> or <paramref name="info"/> is null.</exception>
    /// <exception cref="IOException">When the folder or files cannot be created.</exception>
    /// <exception cref="UnauthorizedAccessException">When the parent is not writable.</exception>
    public FrameRecorder(string parent, RecordingInfo info, TimeZoneInfo? zone = null)
    {
        ArgumentNullException.ThrowIfNull(parent);
        ArgumentNullException.ThrowIfNull(info);
        string name = FrameRecording.FolderName(info.Started, zone);
        string path = Path.Combine(parent, name);
        for (int n = 2; Directory.Exists(path); n++)
        {
            if (n > 1000) throw new IOException("Too many recordings with the same name.");
            path = Path.Combine(parent, $"{name} ({n})");
        }
        Directory.CreateDirectory(path);
        Folder = path;
        AtomicFile.WriteAllBytes(Path.Combine(path, FrameRecording.InfoFile),
            JsonSerializer.SerializeToUtf8Bytes(info, new JsonSerializerOptions(FrameRecording.Options) { WriteIndented = true }));
        File.WriteAllBytes(Path.Combine(path, FrameRecording.FramesFile), Array.Empty<byte>());
    }

    /// <summary>The recording folder.</summary>
    public string Folder { get; }

    /// <summary>How many frames have been accepted (0 to <see cref="MaxFrames"/>). Use from one thread, as Swift's session does.</summary>
    public int FrameCount { get; private set; }

    /// <summary>True once <see cref="MaxFrames"/> frames have been accepted.</summary>
    public bool IsFull => FrameCount >= MaxFrames;

    /// <summary>How many queued writes failed on disk (full disk, folder removed...); those frames are missing from the recording.</summary>
    public int FailedWrites => Volatile.Read(ref failedWrites);

    /// <summary>Saves the frame unless the rate or size cap says to skip it. The pixels are copied, so the caller may reuse the image.</summary>
    /// <param name="image">The frame.</param>
    /// <param name="result">The analysis made at the time.</param>
    /// <param name="mode">The analysis mode.</param>
    /// <param name="settings">The camera settings in use.</param>
    /// <param name="now">The time of the frame; null means now. Frames closer than 1 / <see cref="MaxFramesPerSecond"/> seconds are skipped.</param>
    /// <returns>True if the frame was accepted.</returns>
    /// <exception cref="ArgumentNullException">When <paramref name="image"/>, <paramref name="result"/> or <paramref name="settings"/> is null.</exception>
    public bool Add(LumaImage image, AnalysisResult result, AnalysisMode mode, CameraSettings settings, DateTimeOffset? now = null)
    {
        ArgumentNullException.ThrowIfNull(image);
        ArgumentNullException.ThrowIfNull(result);
        ArgumentNullException.ThrowIfNull(settings);
        var at = now ?? DateTimeOffset.UtcNow;
        if (IsFull) return false;
        if (lastFrame is { } last && (at - last).TotalSeconds < 1 / MaxFramesPerSecond) return false;
        lastFrame = at;
        FrameCount++;
        var record = new RecordedFrame(FrameCount, (at - started).TotalSeconds, $"frame-{FrameCount:D5}.png", mode, settings, result);
        var copy = new LumaImage(image.Width, image.Height, (byte[])image.Pixels.Clone());
        lock (queueGate) queue = queue.ContinueWith(_ => Write(copy, record), TaskScheduler.Default);
        return true;
    }

    /// <summary>
    /// Writes a frame's picture, then its line (so a line never names a missing picture). The line is encoded first, so a
    /// frame that cannot be encoded (a non-finite number) writes nothing; a picture whose line then fails is removed. Any
    /// failure is counted in <see cref="FailedWrites"/> and never escapes, so the queue and <see cref="FinishAsync"/> do not fault.
    /// </summary>
    /// <param name="image">The private copy of the frame.</param>
    /// <param name="record">The record to append.</param>
    private void Write(LumaImage image, RecordedFrame record)
    {
        var picture = Path.Combine(Folder, record.File);
        bool pictureWritten = false;
        try
        {
            var line = JsonSerializer.SerializeToUtf8Bytes(record, FrameRecording.Options).Append((byte)'\n').ToArray();
            AtomicFile.WriteAllBytes(picture, Png.EncodeGray8(image));
            pictureWritten = true;
            using var stream = new FileStream(Path.Combine(Folder, FrameRecording.FramesFile), FileMode.Append, FileAccess.Write);
            stream.Write(line);
        }
        catch (Exception)
        {
            Interlocked.Increment(ref failedWrites);
            if (pictureWritten)
            {
                try { File.Delete(picture); } catch (Exception) { /* best effort: the picture is only an orphan */ }
            }
        }
    }

    /// <summary>Waits until everything queued is on disk.</summary>
    /// <returns>A task that completes when every write accepted so far has finished.</returns>
    public Task FinishAsync()
    {
        lock (queueGate) return queue;
    }
}
