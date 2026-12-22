// windows/CollimationBuddy.Core.Tests/FrameRecordingTests.cs
// Purpose:
//   Tests of FrameRecording, RecordedFrame, RecordingInfo and FrameRecorder: the Swift-written recording
//   folders read and write back as the same JSON, damaged recordings load what is good, and the recorder caps
//   its rate and size.
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

using System.Text;
using System.Text.Json;
using CollimationBuddy.Core;

namespace CollimationBuddy.Core.Tests;

/// <summary>Tests for FrameRecording.cs.</summary>
public class FrameRecordingTests : IDisposable
{
    /// <summary>Folder holding the recording fixtures.</summary>
    internal static readonly string FixtureDir = Path.Combine(AppContext.BaseDirectory, "Parity", "recording");

    /// <summary>Scratch folders created by a test, removed afterwards.</summary>
    private readonly List<string> temp = new();

    /// <summary>Removes the scratch folders.</summary>
    public void Dispose()
    {
        foreach (var d in temp) { try { Directory.Delete(d, true); } catch (IOException) { } }
        GC.SuppressFinalize(this);
    }

    /// <summary>Makes an empty scratch folder.</summary>
    /// <returns>Its path.</returns>
    private string NewTemp()
    {
        var d = Path.Combine(Path.GetTempPath(), "cb-rec-" + Guid.NewGuid());
        Directory.CreateDirectory(d);
        temp.Add(d);
        return d;
    }

    /// <summary>Copies a Swift recording folder into a scratch folder a test may damage.</summary>
    /// <param name="id">The fixture case id.</param>
    /// <returns>The copy's path.</returns>
    private string CopyOfSwiftFolder(string id)
    {
        var target = Path.Combine(NewTemp(), "rec");
        Directory.CreateDirectory(target);
        foreach (var f in Directory.GetFiles(Path.Combine(FixtureDir, id, "folder"))) File.Copy(f, Path.Combine(target, Path.GetFileName(f)));
        return target;
    }

    /// <summary>The info and first frames line of Swift's three-frame fixture.</summary>
    /// <returns>The raw lines of frames.jsonl.</returns>
    private static string[] SwiftLines() => File.ReadAllLines(Path.Combine(FixtureDir, "three-frames", "folder", "frames.jsonl"));

    /// <summary>The Swift folder loads with its info, three frames, and no complaints.</summary>
    [Fact]
    public void Recording_LoadsSwiftFolder()
    {
        var r = FrameRecording.Load(Path.Combine(FixtureDir, "three-frames", "folder"));
        Assert.Null(r.Error);
        Assert.Empty(r.Warnings);
        Assert.Equal(3, r.Frames.Count);
        Assert.Equal(ObservingMode.Night, r.Info!.ObservingMode);
        Assert.Equal("1.2.3", r.Info.AppVersion);
        Assert.Equal("iPhone Test", r.Info.Device);
        Assert.True(r.Info.UsesSimulatedStar);
        Assert.Equal(new DateTimeOffset(2026, 5, 9, 6, 13, 20, TimeSpan.Zero), r.Info.Started);
        Assert.Equal(new[] { 1, 2, 3 }, r.Frames.Select(f => f.Record.Index));
        Assert.Equal(new[] { AnalysisMode.Coarse, AnalysisMode.Coarse, AnalysisMode.Fine }, r.Frames.Select(f => f.Record.AnalysisMode));
        Assert.Equal(1.25, r.Frames[2].Record.Time);
        Assert.Equal(0.02, r.Frames[1].Record.CameraSettings.ExposureDuration);
        Assert.Equal((120, 90), (r.Frames[0].Image.Width, r.Frames[0].Image.Height));
    }

    /// <summary>The pixels C# decodes equal the pixels Swift decoded.</summary>
    [Fact]
    public void Recording_DecodesSameAsSwift()
    {
        var r = FrameRecording.Load(Path.Combine(FixtureDir, "three-frames", "folder"));
        for (int i = 0; i < 3; i++)
        {
            var expected = Pgm.Load(Path.Combine(FixtureDir, "three-frames", "expected", $"frame-{i + 1:D5}.pgm"));
            Assert.Equal(expected.Pixels, r.Frames[i].Image.Pixels);
        }
    }

    /// <summary>Records and info read from Swift JSON write back as the same JSON (structurally), and info as the same ISO date text.</summary>
    [Fact]
    public void Recording_JsonRoundTripsSwiftOutput()
    {
        foreach (var line in SwiftLines())
        {
            var frame = JsonSerializer.Deserialize<RecordedFrame>(line, SwiftJson.Options)!;
            using var swift = JsonDocument.Parse(line);
            using var back = JsonDocument.Parse(JsonSerializer.Serialize(frame, SwiftJson.Options));
            JsonAssert.Same(swift.RootElement, back.RootElement, "frame");
            // (Record equality would compare the sector-profile lists by reference, so compare the JSON text.)
            Assert.Equal(back.RootElement.GetRawText(),
                JsonSerializer.Serialize(JsonSerializer.Deserialize<RecordedFrame>(back.RootElement.GetRawText(), SwiftJson.Options), SwiftJson.Options));
        }
        var infoText = File.ReadAllText(Path.Combine(FixtureDir, "three-frames", "folder", "recording.json"));
        var info = JsonSerializer.Deserialize<RecordingInfo>(infoText, SwiftJson.Options)!;
        using var infoSwift = JsonDocument.Parse(infoText);
        using var infoBack = JsonDocument.Parse(JsonSerializer.Serialize(info, SwiftJson.Options));
        JsonAssert.Same(infoSwift.RootElement, infoBack.RootElement, "info");
        Assert.Equal("2026-05-09T06:13:20Z", infoBack.RootElement.GetProperty("started").GetString());
    }

    /// <summary>ISO dates: fractions and offsets read, writing truncates to whole seconds in UTC, and bad text is rejected.</summary>
    [Fact]
    public void Info_Dates_FollowSwiftIso8601()
    {
        // The JSON of a recording that started at the given time, itself given as JSON.
        string Json(string started) => "{\"appVersion\":\"a\",\"device\":\"d\",\"observingMode\":\"day\",\"usesSimulatedStar\":false,\"started\":" + started + "}";
        var utc = new DateTimeOffset(2026, 5, 9, 6, 13, 20, TimeSpan.Zero);
        Assert.Equal(utc, JsonSerializer.Deserialize<RecordingInfo>(Json("\"2026-05-09T06:13:20Z\""), SwiftJson.Options)!.Started);
        Assert.Equal(utc.AddSeconds(0.5), JsonSerializer.Deserialize<RecordingInfo>(Json("\"2026-05-09T06:13:20.5Z\""), SwiftJson.Options)!.Started);
        Assert.Equal(utc, JsonSerializer.Deserialize<RecordingInfo>(Json("\"2026-05-09T07:13:20+01:00\""), SwiftJson.Options)!.Started);
        Assert.Equal(utc, JsonSerializer.Deserialize<RecordingInfo>(Json("\"2026-05-09T07:13:20+0100\""), SwiftJson.Options)!.Started);
        foreach (var bad in new[] { "\"2026-05-09 06:13:20Z\"", "\"yesterday\"", "800000000", "null", "\"\"" })
            Assert.ThrowsAny<Exception>(() => JsonSerializer.Deserialize<RecordingInfo>(Json(bad), SwiftJson.Options));
        var written = JsonSerializer.Serialize(new RecordingInfo("a", "d", ObservingMode.Day, false, utc.AddSeconds(0.999).ToOffset(TimeSpan.FromHours(5))), SwiftJson.Options);
        Assert.Contains("\"started\":\"2026-05-09T06:13:20Z\"", written);
    }

    /// <summary>Required values must be present and not null (the .NET JSON reader does not check nullability itself).</summary>
    [Fact]
    public void Recording_NullOrMissingRequiredValues_AreRejected()
    {
        var good = SwiftLines()[0];
        foreach (var key in new[] { "file", "cameraSettings", "result", "analysisMode", "index", "time" })
        {
            var node = System.Text.Json.Nodes.JsonNode.Parse(good)!.AsObject();
            node[key] = null;
            Assert.ThrowsAny<Exception>(() => JsonSerializer.Deserialize<RecordedFrame>(node.ToJsonString(), SwiftJson.Options));
            node.Remove(key);
            Assert.ThrowsAny<Exception>(() => JsonSerializer.Deserialize<RecordedFrame>(node.ToJsonString(), SwiftJson.Options));
        }
        Assert.Throws<ArgumentNullException>(() => new RecordedFrame(1, 0, null!, AnalysisMode.Coarse, CameraSettings.Default, FrameRecording.Load(Path.Combine(FixtureDir, "three-frames", "folder")).Frames[0].Record.Result));
        Assert.Throws<ArgumentNullException>(() => new RecordingInfo(null!, "d", ObservingMode.Day, false));
        Assert.Throws<ArgumentNullException>(() => new RecordingInfo("a", null!, ObservingMode.Day, false));
    }

    /// <summary>The folder name is "yyyy-MM-dd HH.mm.ss" in the given zone.</summary>
    [Fact]
    public void FolderName_UsesDotsAndTheGivenZone()
    {
        var t = new DateTimeOffset(2026, 11, 30, 21, 15, 3, TimeSpan.Zero);
        Assert.Equal("2026-11-30 21.15.03", FrameRecording.FolderName(t, TimeZoneInfo.Utc));
        Assert.Equal("2026-11-30 22.15.03", FrameRecording.FolderName(t, TimeZoneInfo.CreateCustomTimeZone("x", TimeSpan.FromHours(1), "x", "x")));
        Assert.Equal(FrameRecording.FolderName(t, TimeZoneInfo.Local), FrameRecording.FolderName(t));
    }

    /// <summary>A frames file cut in the middle of its last line loads every complete frame.</summary>
    [Fact]
    public void Recording_TruncatedFramesFile_LoadsGoodFrames()
    {
        var dir = CopyOfSwiftFolder("collimated-run");
        var path = Path.Combine(dir, "frames.jsonl");
        var bytes = File.ReadAllBytes(path);
        File.WriteAllBytes(path, bytes[..(bytes.Length - 40)]);
        var r = FrameRecording.Load(dir);
        Assert.Null(r.Error);
        Assert.Equal(11, r.Frames.Count);
        Assert.Single(r.Warnings);
        Assert.Equal(Enumerable.Range(1, 11), r.Frames.Select(f => f.Record.Index));
    }

    /// <summary>Every possible truncation of frames.jsonl loads without throwing and never loses a complete line.</summary>
    [Fact]
    public void Recording_FramesFileCutAnywhere_NeverThrowsOrLosesCompleteLines()
    {
        var dir = CopyOfSwiftFolder("three-frames");
        var path = Path.Combine(dir, "frames.jsonl");
        var bytes = File.ReadAllBytes(path);
        for (int n = 0; n <= bytes.Length; n += 37)
        {
            File.WriteAllBytes(path, bytes[..n]);
            var complete = bytes[..n].Count(b => b == (byte)'\n');
            var r = FrameRecording.Load(dir);
            Assert.Null(r.Error);
            Assert.True(r.Frames.Count >= complete, $"cut at {n}: {r.Frames.Count} frames, {complete} complete lines");
        }
    }

    /// <summary>A damaged line in the middle is skipped with a warning; the lines around it load.</summary>
    [Fact]
    public void Recording_CorruptLineInTheMiddle_IsSkipped()
    {
        var dir = CopyOfSwiftFolder("three-frames");
        var lines = SwiftLines();
        File.WriteAllText(Path.Combine(dir, "frames.jsonl"), lines[0] + "\n{ this is not json\n\n" + lines[1] + "\n" + lines[2] + "\n");
        var r = FrameRecording.Load(dir);
        Assert.Null(r.Error);
        Assert.Equal(new[] { 1, 2, 3 }, r.Frames.Select(f => f.Record.Index));
        Assert.Single(r.Warnings);
    }

    /// <summary>Lines with CRLF endings, and a file that is only garbage or empty, load without throwing.</summary>
    [Fact]
    public void Recording_OddFramesFiles_Load()
    {
        var dir = CopyOfSwiftFolder("three-frames");
        var path = Path.Combine(dir, "frames.jsonl");
        File.WriteAllText(path, string.Join("\r\n", SwiftLines()) + "\r\n");
        Assert.Equal(3, FrameRecording.Load(dir).Frames.Count);

        File.WriteAllBytes(path, Array.Empty<byte>());
        var empty = FrameRecording.Load(dir);
        Assert.Null(empty.Error);
        Assert.Empty(empty.Frames);

        var noise = new byte[2000];
        new Random(3).NextBytes(noise);
        File.WriteAllBytes(path, noise);
        var garbage = FrameRecording.Load(dir);
        Assert.Empty(garbage.Frames);
        Assert.NotEmpty(garbage.Warnings);
    }

    /// <summary>A missing folder or frames file is an error value, not an exception; recording.json still loads.</summary>
    [Fact]
    public void Recording_MissingPieces_ReturnErrorValues()
    {
        Assert.NotNull(FrameRecording.Load(Path.Combine(NewTemp(), "nothing")).Error);
        var dir = CopyOfSwiftFolder("three-frames");
        File.Delete(Path.Combine(dir, "frames.jsonl"));
        var r = FrameRecording.Load(dir);
        Assert.NotNull(r.Error);
        Assert.Empty(r.Frames);
        Assert.NotNull(r.Info);
        Assert.Throws<ArgumentNullException>(() => FrameRecording.Load(null!));
    }

    /// <summary>A missing or unreadable recording.json gives a null Info (and a warning when it exists), frames still load.</summary>
    [Fact]
    public void Recording_DamagedInfo_StillLoadsFrames()
    {
        var dir = CopyOfSwiftFolder("three-frames");
        var info = Path.Combine(dir, "recording.json");
        File.Delete(info);
        var missing = FrameRecording.Load(dir);
        Assert.Null(missing.Info);
        Assert.Equal(3, missing.Frames.Count);
        Assert.Empty(missing.Warnings);
        foreach (var content in new[] { "", "{", "[]", "null", "{\"appVersion\":\"x\"}", "\u0000\u0001" })
        {
            File.WriteAllText(info, content);
            var r = FrameRecording.Load(dir);
            Assert.Null(r.Info);
            Assert.Equal(3, r.Frames.Count);
            Assert.Null(r.Error);
            Assert.NotEmpty(r.Warnings);
        }
    }

    /// <summary>A recording from a newer build (unknown mode values, extra keys) loads what it can and keeps the good frames.</summary>
    [Fact]
    public void Recording_NewerVersion_KeepsGoodFrames()
    {
        var dir = CopyOfSwiftFolder("three-frames");
        File.WriteAllText(Path.Combine(dir, "recording.json"),
            "{\"appVersion\":\"9.0\",\"device\":\"d\",\"observingMode\":\"twilight\",\"started\":\"2026-05-09T06:13:20Z\",\"usesSimulatedStar\":true,\"newField\":[1,2]}");
        var lines = SwiftLines();
        var extra = JsonSerializer.Deserialize<System.Text.Json.Nodes.JsonObject>(lines[0])!;
        extra["futureField"] = "yes";
        var future = JsonSerializer.Deserialize<System.Text.Json.Nodes.JsonObject>(lines[1])!;
        future["analysisMode"] = "ultraFine";
        File.WriteAllText(Path.Combine(dir, "frames.jsonl"), extra.ToJsonString() + "\n" + future.ToJsonString() + "\n" + lines[2] + "\n");
        var r = FrameRecording.Load(dir);
        Assert.Null(r.Error);
        Assert.Null(r.Info);
        Assert.Equal(new[] { 1, 3 }, r.Frames.Select(f => f.Record.Index));
        Assert.Equal(2, r.Warnings.Count);
    }

    /// <summary>Frames whose picture is missing, damaged or named outside the folder are skipped; the rest load.</summary>
    [Fact]
    public void Recording_BadPictures_AreSkipped()
    {
        var dir = CopyOfSwiftFolder("three-frames");
        File.Delete(Path.Combine(dir, "frame-00001.png"));
        File.WriteAllBytes(Path.Combine(dir, "frame-00002.png"), new byte[] { 1, 2, 3 });
        var r = FrameRecording.Load(dir);
        Assert.Equal(new[] { 3 }, r.Frames.Select(f => f.Record.Index));
        Assert.Equal(2, r.Warnings.Count);

        var outside = Path.Combine(NewTemp(), "secret.png");
        File.WriteAllBytes(outside, Png.EncodeGray8(new LumaImage(2, 2, 7)));
        var lines = SwiftLines();
        foreach (var name in new[] { outside, "../" + Path.GetFileName(outside), "sub/x.png", "", "..", "a\u0000b.png" })
        {
            var node = JsonSerializer.Deserialize<System.Text.Json.Nodes.JsonObject>(lines[0])!;
            node["file"] = name;
            File.WriteAllText(Path.Combine(dir, "frames.jsonl"), node.ToJsonString() + "\n");
            var bad = FrameRecording.Load(dir);
            Assert.Empty(bad.Frames);
            Assert.Single(bad.Warnings);
        }
    }

    /// <summary>Port of Swift's "recordsAndReplays": 20 of 80 frames kept at 10 fps, then loaded and reported.</summary>
    [Fact]
    public async Task Recorder_RecordsAndReplays()
    {
        var source = FrameRecording.Load(Path.Combine(FixtureDir, "collimated-run", "folder"));
        var parent = NewTemp();
        var recorder = new FrameRecorder(parent, new RecordingInfo("test", "test", ObservingMode.Day, true, new DateTimeOffset(2026, 11, 30, 21, 15, 3, TimeSpan.Zero)),
            TimeZoneInfo.Utc);
        Assert.Equal(Path.Combine(parent, "2026-11-30 21.15.03"), recorder.Folder);
        var start = DateTimeOffset.UtcNow;
        int kept = 0;
        for (int i = 0; i < 80; i++)
        {
            var frame = source.Frames[i % source.Frames.Count];
            if (recorder.Add(frame.Image, frame.Record.Result, AnalysisMode.Coarse, CameraSettings.Default, start + TimeSpan.FromMilliseconds(100 * i))) kept++;
        }
        await recorder.FinishAsync();
        Assert.Equal(20, kept); // every 4th frame: 0.4 s apart is the first gap of at least 1/3 s
        Assert.Equal(20, recorder.FrameCount);
        Assert.Equal(0, recorder.FailedWrites);

        var loaded = FrameRecording.Load(recorder.Folder);
        Assert.Null(loaded.Error);
        Assert.Empty(loaded.Warnings);
        Assert.Equal(ObservingMode.Day, loaded.Info!.ObservingMode);
        Assert.Equal(20, loaded.Frames.Count);
        Assert.Equal(Enumerable.Range(1, 20), loaded.Frames.Select(f => f.Record.Index));
        Assert.Equal(source.Frames[0].Image.Pixels, loaded.Frames[0].Image.Pixels);
        Assert.True(loaded.Frames[1].Record.Time > loaded.Frames[0].Record.Time);

        var summary = RecordingReport.Make(loaded.Frames).Summaries[0];
        Assert.Equal(20, summary.Usable);
        Assert.True(summary.WouldDeclareCollimated[CollimationTolerance.Standard]);
        Assert.True(summary.MaxChangeFromRecorded < 1e-9);
    }

    /// <summary>The recorder keeps at most 600 frames and then refuses more.</summary>
    [Fact]
    public async Task Recorder_StopsAtMaxFrames()
    {
        var result = FrameRecording.Load(Path.Combine(FixtureDir, "three-frames", "folder")).Frames[0].Record.Result;
        var recorder = new FrameRecorder(NewTemp(), new RecordingInfo("t", "t", ObservingMode.Night, false));
        var image = new LumaImage(4, 4, 9);
        var start = DateTimeOffset.UtcNow;
        for (int i = 0; i < FrameRecorder.MaxFrames; i++)
        {
            Assert.False(recorder.IsFull);
            Assert.True(recorder.Add(image, result, AnalysisMode.Coarse, CameraSettings.Default, start + TimeSpan.FromSeconds(i)));
        }
        Assert.True(recorder.IsFull);
        Assert.False(recorder.Add(image, result, AnalysisMode.Coarse, CameraSettings.Default, start + TimeSpan.FromSeconds(10000)));
        Assert.Equal(600, recorder.FrameCount);
        await recorder.FinishAsync();
        Assert.Equal(600, FrameRecording.Load(recorder.Folder).Frames.Count);
        Assert.Equal(600, Directory.GetFiles(recorder.Folder, "frame-*.png").Length);
    }

    /// <summary>Changing the caller's image after Add does not change what is recorded.</summary>
    [Fact]
    public async Task Recorder_CopiesThePixels()
    {
        var result = FrameRecording.Load(Path.Combine(FixtureDir, "three-frames", "folder")).Frames[0].Record.Result;
        var recorder = new FrameRecorder(NewTemp(), new RecordingInfo("t", "t", ObservingMode.Night, false));
        var image = new LumaImage(4, 4, 9);
        Assert.True(recorder.Add(image, result, AnalysisMode.Coarse, CameraSettings.Default));
        Array.Fill(image.Pixels, (byte)200);
        await recorder.FinishAsync();
        Assert.All(FrameRecording.Load(recorder.Folder).Frames[0].Image.Pixels, p => Assert.Equal(9, p));
    }

    /// <summary>Two recordings starting in the same second get different folders (Swift would reuse and empty the first).</summary>
    [Fact]
    public void Recorder_SameSecond_DoesNotReuseAFolder()
    {
        var parent = NewTemp();
        var info = new RecordingInfo("t", "t", ObservingMode.Night, false, new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero));
        var a = new FrameRecorder(parent, info, TimeZoneInfo.Utc);
        var b = new FrameRecorder(parent, info, TimeZoneInfo.Utc);
        Assert.NotEqual(a.Folder, b.Folder);
        Assert.True(File.Exists(Path.Combine(a.Folder, FrameRecording.InfoFile)));
        Assert.True(File.Exists(Path.Combine(b.Folder, FrameRecording.FramesFile)));
        Assert.Throws<ArgumentNullException>(() => new FrameRecorder(null!, info));
        Assert.Throws<ArgumentNullException>(() => new FrameRecorder(parent, null!));
    }

    /// <summary>A write that fails on disk is counted, does not throw, and the recording up to then stays loadable.</summary>
    [Fact]
    public async Task Recorder_DiskFailure_IsCountedNotThrown()
    {
        var result = FrameRecording.Load(Path.Combine(FixtureDir, "three-frames", "folder")).Frames[0].Record.Result;
        var recorder = new FrameRecorder(NewTemp(), new RecordingInfo("t", "t", ObservingMode.Night, false));
        var image = new LumaImage(4, 4, 9);
        Assert.True(recorder.Add(image, result, AnalysisMode.Coarse, CameraSettings.Default));
        await recorder.FinishAsync();
        Directory.Delete(recorder.Folder, true);
        Assert.True(recorder.Add(image, result, AnalysisMode.Coarse, CameraSettings.Default, DateTimeOffset.UtcNow.AddSeconds(5)));
        await recorder.FinishAsync();
        Assert.Equal(1, recorder.FailedWrites);
    }

    /// <summary>Recording.json is pretty printed and frames.jsonl lines have sorted keys like Swift's.</summary>
    [Fact]
    public async Task Recorder_WritesSwiftStyleFiles()
    {
        var result = FrameRecording.Load(Path.Combine(FixtureDir, "three-frames", "folder")).Frames[0].Record.Result;
        var recorder = new FrameRecorder(NewTemp(), new RecordingInfo("t", "t", ObservingMode.Night, false));
        recorder.Add(new LumaImage(4, 4, 9), result, AnalysisMode.Coarse, CameraSettings.Default);
        await recorder.FinishAsync();
        var info = File.ReadAllText(Path.Combine(recorder.Folder, "recording.json"));
        Assert.Contains("\n", info);
        var line = File.ReadAllText(Path.Combine(recorder.Folder, "frames.jsonl"), Encoding.UTF8);
        Assert.StartsWith("{\"analysisMode\":\"coarse\",\"cameraSettings\":", line);
        Assert.EndsWith("\n", line);
        using var doc = JsonDocument.Parse(line.Split('\n')[0]);
        Assert.Equal(new[] { "analysisMode", "cameraSettings", "file", "index", "result", "time" },
            doc.RootElement.EnumerateObject().Select(p => p.Name));
        Assert.Equal("frame-00001.png", doc.RootElement.GetProperty("file").GetString());
    }

    /// <summary>A frame that cannot be encoded (a NaN in the result) is counted, leaves no picture, and never faults FinishAsync or later frames.</summary>
    [Fact]
    public async Task Recorder_NonFiniteResult_IsCountedWithoutOrphanPicture()
    {
        var result = FrameRecording.Load(Path.Combine(FixtureDir, "three-frames", "folder")).Frames[0].Record.Result;
        var recorder = new FrameRecorder(NewTemp(), new RecordingInfo("t", "t", ObservingMode.Night, false));
        var image = new LumaImage(4, 4, 9);
        var t0 = DateTimeOffset.UtcNow;
        Assert.True(recorder.Add(image, result with { Background = double.NaN }, AnalysisMode.Coarse, CameraSettings.Default, t0));
        Assert.True(recorder.Add(image, result, AnalysisMode.Coarse, CameraSettings.Default, t0.AddSeconds(5)));
        Assert.True(recorder.Add(image, result with { Peak = double.PositiveInfinity }, AnalysisMode.Coarse, CameraSettings.Default, t0.AddSeconds(10)));
        await recorder.FinishAsync();
        Assert.Equal(2, recorder.FailedWrites);
        Assert.Equal(new[] { "frame-00002.png" }, Directory.GetFiles(recorder.Folder, "*.png").Select(Path.GetFileName).ToArray());
        Assert.Single(File.ReadAllLines(Path.Combine(recorder.Folder, "frames.jsonl")));
    }
}
