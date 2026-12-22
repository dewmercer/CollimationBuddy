// windows/CollimationBuddy.App/Services/SystemEvents.cs
// Purpose:
//   Lets the app finish when Windows signs out, restarts or shuts down, and stop the mount before the PC sleeps.
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

using System.Runtime.InteropServices;

namespace CollimationBuddy.App.Services;

/// <summary>
/// Listens to what Windows tells the window. At sign-out it asks Windows to wait until the session has ended: Windows
/// asks every window first; saying no with a reason holds the sign-out, which goes on by itself once the app is gone.
/// Sleep cannot be held up for longer than the call.
/// </summary>
internal sealed class SystemEvents
{
    /// <summary>Windows asks whether the user's session may end.</summary>
    private const uint QueryEndSession = 0x0011;

    /// <summary>Something happened with the power; the first value says what.</summary>
    private const uint PowerBroadcast = 0x0218;

    /// <summary>The PC goes to sleep, about two seconds from now.</summary>
    private const int Suspend = 4;

    /// <summary>The window's handle.</summary>
    private readonly IntPtr window;

    /// <summary>Called on the UI thread when Windows asks; returns whether the app needs time.</summary>
    private readonly Func<bool> needsTime;

    /// <summary>Called on the UI thread before the PC sleeps.</summary>
    private readonly Action sleeping;

    /// <summary>The window procedure; kept here because Windows holds only a pointer to it.</summary>
    private readonly SubclassProcedure procedure;

    /// <summary>Starts listening. Keep the object as long as the window.</summary>
    /// <param name="window">The window's handle.</param>
    /// <param name="needsTime">Called when Windows asks: starts closing the app and returns true, or returns false when it is ready.</param>
    /// <param name="sleeping">Called before the PC sleeps, perhaps twice; it must return within two seconds.</param>
    public SystemEvents(IntPtr window, Func<bool> needsTime, Action sleeping)
    {
        this.window = window;
        this.needsTime = needsTime;
        this.sleeping = sleeping;
        procedure = Handle;
        SetWindowSubclass(window, procedure, 1, IntPtr.Zero);
        // A PC with Modern Standby tells only windows that asked. Windows ends this with the process.
        RegisterSuspendResumeNotification(window, 0);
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
        // Nothing may throw into Windows.
        if (message == QueryEndSession)
        {
            bool wait = false;
            try { wait = needsTime(); }
            catch (Exception e) when (e is not OutOfMemoryException) { }
            if (wait)
            {
                ShutdownBlockReasonCreate(this.window, "Stopping the telescope mount and saving.");
                return IntPtr.Zero;
            }
        }
        else if (message == PowerBroadcast && wParam == Suspend)
        {
            try { sleeping(); }
            catch (Exception e) when (e is not OutOfMemoryException) { }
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
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowSubclass(IntPtr window, SubclassProcedure procedure, UIntPtr id, IntPtr data);

    /// <summary>Passes a message on.</summary>
    /// <param name="window">The window.</param>
    /// <param name="message">The message.</param>
    /// <param name="wParam">Its first value.</param>
    /// <param name="lParam">Its second value.</param>
    /// <returns>The answer.</returns>
    [DllImport("comctl32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern IntPtr DefSubclassProc(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);

    /// <summary>Asks to be told about sleep, by <see cref="PowerBroadcast"/>.</summary>
    /// <param name="recipient">The window.</param>
    /// <param name="flags">0 for a window.</param>
    /// <returns>The registration, or zero when it failed.</returns>
    [DllImport("user32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern IntPtr RegisterSuspendResumeNotification(IntPtr recipient, uint flags);

    /// <summary>Says why the sign-out has to wait.</summary>
    /// <param name="window">The window.</param>
    /// <param name="reason">Shown by Windows if it takes long.</param>
    /// <returns>True when noted.</returns>
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ShutdownBlockReasonCreate(IntPtr window, string reason);
}
