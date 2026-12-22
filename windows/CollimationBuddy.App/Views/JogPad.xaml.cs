// windows/CollimationBuddy.App/Views/JogPad.xaml.cs
// Purpose:
//   Four arrows around a stop button.
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

using CollimationBuddy.Core;
using CollimationBuddy.ViewModels.Panels;
using Microsoft.UI.Xaml.Controls;

namespace CollimationBuddy.App.Views;

/// <summary>The arrows in the mount panel.</summary>
public sealed partial class JogPad : UserControl
{
    /// <summary>Creates the arrows.</summary>
    public JogPad() => InitializeComponent();

    /// <summary>Connects the buttons.</summary>
    /// <param name="mount">The mount panel.</param>
    internal void Use(MountViewModel mount)
    {
        Up.Use(mount, JogDirection.Up, 56);
        Down.Use(mount, JogDirection.Down, 56);
        Left.Use(mount, JogDirection.Left, 56);
        Right.Use(mount, JogDirection.Right, 56);
        Stop.Command = mount.StopCommand;
    }

    /// <summary>Ends a move.</summary>
    internal void End()
    {
        foreach (JogButton button in new[] { Up, Down, Left, Right }) button.End();
    }
}
