// windows/CollimationBuddy.App/Services/SoundFeedback.cs
// Purpose:
//   The chime when the scope is collimated.
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

using System.Runtime.InteropServices;
using CollimationBuddy.ViewModels;

namespace CollimationBuddy.App.Services;

/// <summary>Sounds from the user's Windows sound scheme. As on a Mac there are no haptics, so only the chime is given.</summary>
internal sealed class SoundFeedback : IFeedback
{
    /// <summary>Play without waiting.</summary>
    private const uint Async = 0x0001;

    /// <summary>Stay silent when the sound is missing.</summary>
    private const uint NoDefault = 0x0002;

    /// <summary>The name is one of the sound scheme's.</summary>
    private const uint Alias = 0x00010000;

    /// <inheritdoc/>
    public void Step() { }

    /// <inheritdoc/>
    public void CalibrationFinished() { }

    /// <inheritdoc/>
    public void Collimated(bool withSound)
    {
        if (withSound) PlaySound("SystemAsterisk", IntPtr.Zero, Alias | Async | NoDefault);
    }

    /// <summary>Plays a sound.</summary>
    /// <param name="name">Its name.</param>
    /// <param name="module">Unused here; zero.</param>
    /// <param name="flags">How to play it.</param>
    /// <returns>False when it could not be played, which is not worth telling anyone.</returns>
    [DllImport("winmm.dll", CharSet = CharSet.Unicode, EntryPoint = "PlaySoundW")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PlaySound(string name, IntPtr module, uint flags);
}
