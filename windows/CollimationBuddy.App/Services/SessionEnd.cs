// windows/CollimationBuddy.App/Services/SessionEnd.cs
// Purpose:
//   Lets the app finish when Windows signs out, restarts or shuts down.
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

using System.Runtime.InteropServices;

namespace CollimationBuddy.App.Services;

/// <summary>
/// Asks Windows to wait at sign-out until the session has ended. Windows asks every window first; saying no with a
/// reason holds the sign-out, which goes on by itself once the app is gone.
/// </summary>
internal sealed class SessionEnd
{
    /// <summary>Windows asks whether the user's session may end.</summary>
    private const uint QueryEndSession = 0x0011;

    /// <summary>The window's handle.</summary>
    private readonly IntPtr window;

    /// <summary>Called on the UI thread when Windows asks; returns whether the app needs time.</summary>
    private readonly Func<bool> needsTime;

    /// <summary>The window procedure; kept here because Windows holds only a pointer to it.</summary>
    private readonly SubclassProcedure procedure;

    /// <summary>Starts listening. Keep the object as long as the window.</summary>
    /// <param name="window">The window's handle.</param>
    /// <param name="needsTime">Called when Windows asks: starts closing the app and returns true, or returns false when it is ready.</param>
    public SessionEnd(IntPtr window, Func<bool> needsTime)
    {
        this.window = window;
        this.needsTime = needsTime;
        procedure = Handle;
        SetWindowSubclass(window, procedure, 1, IntPtr.Zero);
    }

    /// <summary>A window procedure that can be put before the window's own.</summary>
    /// <param name="window">The window.</param>
    /// <param name="message">The message.</param>
    /// <param name="wParam">Its first value.</param>
    /// <param name="lParam">Its second value.</param>
    /// <param name="id">This subclass.</param>
    /// <param name="data">Unused.</param>
    /// <returns>The answer.</returns>
    private delegate IntPtr SubclassProcedure(IntPtr window, uint message, IntPtr wParam, IntPtr lParam, UIntPtr id, IntPtr data);

    /// <inheritdoc cref="SubclassProcedure"/>
    private IntPtr Handle(IntPtr window, uint message, IntPtr wParam, IntPtr lParam, UIntPtr id, IntPtr data)
    {
        if (message == QueryEndSession)
        {
            bool wait = false;
            try { wait = needsTime(); }
            catch (Exception e) when (e is not OutOfMemoryException) { } // nothing may throw into Windows
            if (wait)
            {
                ShutdownBlockReasonCreate(this.window, "Stopping the telescope mount and saving.");
                return IntPtr.Zero;
            }
        }
        return DefSubclassProc(window, message, wParam, lParam);
    }

    /// <summary>Puts a procedure before the window's own.</summary>
    /// <param name="window">The window.</param>
    /// <param name="procedure">The procedure.</param>
    /// <param name="id">Its number.</param>
    /// <param name="data">Passed to it.</param>
    /// <returns>True when done.</returns>
    [DllImport("comctl32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowSubclass(IntPtr window, SubclassProcedure procedure, UIntPtr id, IntPtr data);

    /// <summary>Passes a message on.</summary>
    /// <param name="window">The window.</param>
    /// <param name="message">The message.</param>
    /// <param name="wParam">Its first value.</param>
    /// <param name="lParam">Its second value.</param>
    /// <returns>The answer.</returns>
    [DllImport("comctl32.dll")]
    private static extern IntPtr DefSubclassProc(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);

    /// <summary>Says why the sign-out has to wait.</summary>
    /// <param name="window">The window.</param>
    /// <param name="reason">Shown by Windows if it takes long.</param>
    /// <returns>True when noted.</returns>
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ShutdownBlockReasonCreate(IntPtr window, string reason);
}
