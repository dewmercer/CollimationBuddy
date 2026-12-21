// windows/CollimationBuddy.ViewModels/ShutdownProblems.cs
// Purpose:
//   What did not end cleanly when the session was shut down.
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

namespace CollimationBuddy.ViewModels;

/// <summary>What did not end cleanly in <see cref="ScopeSession.ShutdownAsync"/>.</summary>
[Flags]
public enum ShutdownProblems
{
    /// <summary>Everything ended.</summary>
    None = 0,

    /// <summary>
    /// The mount did not confirm that it stopped, or the link was lost while it moved. Tell the user before the app
    /// closes: it may still be moving, and only the hand control or its power switch can stop it.
    /// </summary>
    Mount = 1,

    /// <summary>The camera did not stop.</summary>
    Camera = 2,

    /// <summary>The last frames of a recording were not all saved.</summary>
    Recording = 4,

    /// <summary>The last changes to the profiles or settings were not saved.</summary>
    Saving = 8,
}
