// windows/CollimationBuddy.App/Views/JogButton.cs
// Purpose:
//   An arrow button that moves the scope while it is held.
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

using CollimationBuddy.Core;
using CollimationBuddy.ViewModels.Panels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;

namespace CollimationBuddy.App.Views;

/// <summary>
/// Moves the star while it is held down. Pressed with the keyboard or by a screen reader, which cannot hold it, it
/// moves the star a little.
/// </summary>
public sealed partial class JogButton : Button
{
    /// <summary>How long such a small move takes.</summary>
    private static readonly TimeSpan Nudge = TimeSpan.FromMilliseconds(300);

    /// <summary>The mount panel; null until <see cref="Use"/>.</summary>
    private MountViewModel? mount;

    /// <summary>The way it moves the star.</summary>
    private JogDirection direction;

    /// <summary>Whether this button is moving the scope.</summary>
    private bool isMoving;

    /// <summary>Whether the next click comes from the mouse, a pen or a finger, which moved the scope already.</summary>
    private bool isPointerClick;

    /// <summary>Counts the moves, so that the end of an old small move does not end a new one.</summary>
    private int moves;

    /// <summary>Creates the button.</summary>
    public JogButton()
    {
        Padding = new Thickness(0);
        IsHoldingEnabled = false; // holding a finger on it is not a right click
        IsRightTapEnabled = false;
        AddHandler(PointerPressedEvent, new PointerEventHandler(OnPressed), handledEventsToo: true);
        AddHandler(PointerReleasedEvent, new PointerEventHandler((_, _) => End()), handledEventsToo: true);
        AddHandler(PointerCanceledEvent, new PointerEventHandler((_, _) => End()), handledEventsToo: true);
        AddHandler(PointerCaptureLostEvent, new PointerEventHandler((_, _) =>
        {
            End();
            DispatcherQueue.TryEnqueue(() => isPointerClick = false);
        }), handledEventsToo: true);
        Click += OnClick;
        Unloaded += (_, _) => End();
        IsEnabledChanged += (_, _) => { if (!IsEnabled) End(); };
    }

    /// <summary>Connects the button.</summary>
    /// <param name="panel">The mount panel.</param>
    /// <param name="way">The way it moves the star.</param>
    /// <param name="size">Its width and height.</param>
    internal void Use(MountViewModel panel, JogDirection way, double size)
    {
        mount = panel;
        direction = way;
        Width = Height = size;
        CornerRadius = new CornerRadius(size / 2);
        Content = new FontIcon
        {
            FontSize = size / 3,
            Glyph = way switch { JogDirection.Up => "\uE74A", JogDirection.Down => "\uE74B", JogDirection.Left => "\uE72B", _ => "\uE72A" },
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(this, $"Move star {way.ToString().ToLowerInvariant()}");
    }

    /// <summary>Ends the move, also when the button is still down: a dialog opens or the window loses the focus.</summary>
    internal void End()
    {
        if (!isMoving) return;
        isMoving = false;
        mount?.EndJog();
    }

    /// <summary>Starts a move.</summary>
    private void Begin()
    {
        if (mount is null) return;
        moves++;
        isMoving = true;
        mount.BeginJog(direction);
    }

    /// <summary>The mouse, a pen or a finger went down on it.</summary>
    /// <param name="sender">This button.</param>
    /// <param name="e">Which one, and how.</param>
    private void OnPressed(object sender, PointerRoutedEventArgs e)
    {
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        isPointerClick = true;
        Begin();
    }

    /// <summary>It was clicked. After a hold that means nothing; otherwise the star moves a little.</summary>
    /// <param name="sender">This button.</param>
    /// <param name="e">Unused.</param>
    private async void OnClick(object sender, RoutedEventArgs e)
    {
        if (isPointerClick) return;
        Begin();
        int move = moves;
        await Task.Delay(Nudge);
        if (move == moves) End();
    }
}
