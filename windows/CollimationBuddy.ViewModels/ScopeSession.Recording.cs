// windows/CollimationBuddy.ViewModels/ScopeSession.Recording.cs
// Purpose:
//   Saving camera frames for tuning.
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

using CollimationBuddy.Core;

namespace CollimationBuddy.ViewModels;

/// <content>Recording frames.</content>
public sealed partial class ScopeSession
{
    /// <summary>The recording in progress, or null.</summary>
    private FrameRecorder? recorder;

    /// <summary>What was last asked for; the folder may still be being made.</summary>
    private bool wantsRecording;

    /// <summary>Goes up with every request, so a folder made for an older one is let go.</summary>
    private int recordingRequest;

    /// <summary>Completes when the frames of every ended recording are on disk.</summary>
    private Task recordingsEnded = Task.CompletedTask;

    /// <summary>Backs <see cref="RecordedFrames"/>.</summary>
    private int? recordedFrames;

    /// <summary>Frames saved so far; null when not recording.</summary>
    public int? RecordedFrames { get => recordedFrames; private set => SetProperty(ref recordedFrames, value); }

    /// <summary>Starts or ends a recording. A failure is shown in <see cref="StatusMessage"/>.</summary>
    /// <param name="enabled">Whether to record.</param>
    /// <returns>A task that completes when recording has begun, or when the last frame is on disk; it never faults.</returns>
    public async Task SetRecordingAsync(bool enabled)
    {
        services.Ui.VerifyAccess();
        if (enabled == wantsRecording || (enabled && IsClosing)) return;
        wantsRecording = enabled;
        int request = ++recordingRequest;
        if (!enabled)
        {
            if (recorder is { } ending) recordingsEnded = Task.WhenAll(recordingsEnded, ending.FinishAsync());
            recorder = null;
            RecordedFrames = null;
            await recordingsEnded;
            return;
        }
        var info = new RecordingInfo(services.AppVersion, "Windows PC", preferences.ObservingMode, UsesSimulatedStar, services.Time.GetUtcNow());
        try
        {
            FrameRecorder opened = await Task.Run(() => new FrameRecorder(services.RecordingsDirectory, info));
            if (request != recordingRequest) return;
            recorder = opened;
            RecordedFrames = 0;
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            if (request != recordingRequest) return;
            wantsRecording = false;
            StatusMessage = $"Could not start recording: {e.Message}";
        }
    }

    /// <summary>Saves a frame if recording, and ends a full recording.</summary>
    /// <param name="image">The picture on screen.</param>
    /// <param name="result">Its analysis.</param>
    private void Record(LumaImage image, AnalysisResult result)
    {
        if (recorder is null) return;
        if (recorder.Add(image, result, AnalysisMode, CameraSettings, services.Time.GetUtcNow())) RecordedFrames = recorder.FrameCount;
        if (recorder.IsFull) _ = SetRecordingAsync(false);
    }
}
