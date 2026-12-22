// windows/CollimationBuddy.ViewModels/Panels/KeyboardJog.cs
// Purpose:
//   Moves the scope with the keyboard.
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

using CollimationBuddy.Core;

namespace CollimationBuddy.ViewModels.Panels;

/// <summary>The keys that move the scope.</summary>
public enum JogKey
{
    /// <summary>Moves the star up.</summary>
    Up,

    /// <summary>Moves the star down.</summary>
    Down,

    /// <summary>Moves the star left.</summary>
    Left,

    /// <summary>Moves the star right.</summary>
    Right,

    /// <summary>Stops the mount.</summary>
    Space,

    /// <summary>Recenters the star.</summary>
    R,
}

/// <summary>What the control with the focus does with keys itself.</summary>
public enum KeyUse
{
    /// <summary>Nothing, or only Space and Enter, like a button.</summary>
    None,

    /// <summary>It uses the arrow keys, like a slider or a list.</summary>
    Arrows,

    /// <summary>It takes text.</summary>
    Text,
}

/// <summary>Moves the scope with the keyboard: hold an arrow to move, Space stops, R recenters. UI thread only.</summary>
/// <param name="mount">The mount panel.</param>
public sealed class KeyboardJog(MountViewModel mount)
{
    /// <summary>The arrow held down, or null.</summary>
    private JogKey? held;

    /// <summary>A key went down.</summary>
    /// <param name="key">The key.</param>
    /// <param name="use">What the focused control uses.</param>
    /// <param name="isRepeat">Whether it was down already and Windows repeats it.</param>
    /// <returns>True when the key was used, so that no control may use it too.</returns>
    public bool KeyDown(JogKey key, KeyUse use, bool isRepeat = false)
    {
        if (!mount.IsConnected || use == KeyUse.Text) return false;
        switch (key)
        {
            case JogKey.Space:
                // Before anything else that Space can do: stopping must not depend on which button has the focus.
                if (!mount.IsMoving && held is null) return false;
                Release();
                mount.StopCommand.Execute(null);
                return true;
            case JogKey.R:
                if (mount.IsMoving || !mount.RecenterCommand.CanExecute(null)) return false;
                if (!isRepeat) mount.RecenterCommand.Execute(null);
                return true;
            default:
                if (use == KeyUse.Arrows) return false;
                if (isRepeat || held == key) return true;
                held = key;
                mount.BeginJog(key switch
                {
                    JogKey.Up => JogDirection.Up,
                    JogKey.Down => JogDirection.Down,
                    JogKey.Left => JogDirection.Left,
                    _ => JogDirection.Right,
                });
                return true;
        }
    }

    /// <summary>A key went up.</summary>
    /// <param name="key">The key.</param>
    /// <returns>True when it ended a move.</returns>
    public bool KeyUp(JogKey key)
    {
        if (held != key) return false;
        Release();
        return true;
    }

    /// <summary>Ends a move, because the key may go up unseen: the window lost the keyboard, or a dialog opens.</summary>
    public void Release()
    {
        if (held is null) return;
        held = null;
        mount.EndJog();
    }
}
