// windows/CollimationBuddy.App/Views/JogOverlay.cs
// Purpose:
//   The arrows around the picture.
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

using CollimationBuddy.Core;
using CollimationBuddy.ViewModels.Drawing;
using CollimationBuddy.ViewModels.Panels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace CollimationBuddy.App.Views;

/// <summary>Four arrows around the picture and a button to recenter, shown while the mount is connected.</summary>
public sealed partial class JogOverlay : Canvas
{
    /// <summary>The size of an arrow.</summary>
    private const double Size = 44;

    /// <summary>The arrows: up, down, left, right.</summary>
    private readonly JogButton[] arrows;

    /// <summary>Recenters, or stops that.</summary>
    private readonly Button recenter = new();

    /// <summary>The mount panel.</summary>
    private readonly MountViewModel mount;

    /// <summary>Creates the arrows.</summary>
    /// <param name="mount">The mount panel.</param>
    public JogOverlay(MountViewModel mount)
    {
        this.mount = mount;
        arrows = new[] { JogDirection.Up, JogDirection.Down, JogDirection.Left, JogDirection.Right }.Select(way =>
        {
            var arrow = new JogButton();
            arrow.Use(mount, way, Size);
            return arrow;
        }).ToArray();
        foreach (JogButton arrow in arrows) Children.Add(arrow);
        recenter.Command = mount.RecenterOrStopCommand;
        Children.Add(recenter);
        mount.PropertyChanged += (_, _) => Update();
        Update();
    }

    /// <summary>Ends a move.</summary>
    internal void End()
    {
        foreach (JogButton arrow in arrows) arrow.End();
    }

    /// <summary>Puts the buttons in their places.</summary>
    /// <param name="picture">Where the picture is.</param>
    /// <param name="width">The width of the view.</param>
    /// <param name="height">The height of the view.</param>
    /// <param name="top">The bottom of what stands above the up arrow.</param>
    internal void Arrange(PictureLayout picture, double width, double height, double top)
    {
        JogLayout at = JogLayout.Around(picture, width, height, top, Size);
        Point2[] places = { at.Up, at.Down, at.Left, at.Right };
        for (int i = 0; i < arrows.Length; i++)
        {
            SetLeft(arrows[i], places[i].X - Size / 2);
            SetTop(arrows[i], places[i].Y - Size / 2);
        }
        SetLeft(recenter, at.Down.X + Size);
        SetTop(recenter, at.Down.Y - 16);
    }

    /// <summary>Shows what is possible now.</summary>
    private void Update()
    {
        Visibility = Show.If(mount.IsConnected);
        recenter.Visibility = Show.If(mount.IsCalibrated);
        recenter.Content = mount.RecenterOrStopTitle;
        AutomationProperties.SetName(recenter, mount.RecenterOrStopTitle == "Stop" ? "Stop recentering" : "Recenter star");
    }
}
