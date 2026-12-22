// windows/CollimationBuddy.App/Services/DisplayAwake.cs
// Purpose:
//   Keeps the display on while the live picture is shown.
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

using Windows.System.Display;

namespace CollimationBuddy.App.Services;

/// <summary>Keeps the display from sleeping. UI thread only.</summary>
internal sealed class DisplayAwake
{
    /// <summary>The request to Windows.</summary>
    private readonly DisplayRequest request = new();

    /// <summary>Whether it is in force; Windows counts requests, so each must be released once.</summary>
    private bool active;

    /// <summary>Turns it on or off.</summary>
    /// <param name="on">Whether the display must stay on.</param>
    public void Set(bool on)
    {
        if (on == active) return;
        try
        {
            if (on) request.RequestActive();
            else request.RequestRelease();
            active = on;
        }
        catch (Exception e) when (e is not OutOfMemoryException) { } // the display then sleeps as usual
    }
}
