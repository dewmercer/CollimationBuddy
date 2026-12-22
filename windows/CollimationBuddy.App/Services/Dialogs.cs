// windows/CollimationBuddy.App/Services/Dialogs.cs
// Purpose:
//   Shows dialogs one at a time, as WinUI allows only one.
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

using CollimationBuddy.App.Themes;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace CollimationBuddy.App.Services;

/// <summary>Dialogs over the window. UI thread only.</summary>
internal static class Dialogs
{
    /// <summary>The dialog on screen, or null.</summary>
    private static ContentDialog? open;

    /// <summary>Raised just before a dialog opens; whatever is being held down must end then.</summary>
    public static event Action? Opening;

    /// <summary>Keeps the open dialog in the app's theme.</summary>
    static Dialogs() => NightTheme.Changed += () => { if (open is not null) open.RequestedTheme = NightTheme.Current; };

    /// <summary>Shows a dialog in place of any other.</summary>
    /// <param name="dialog">The dialog.</param>
    /// <param name="over">An element of the window.</param>
    /// <returns>How it was closed; None when another one took its place.</returns>
    public static async Task<ContentDialogResult> ShowAsync(ContentDialog dialog, FrameworkElement over)
    {
        while (open is { } other)
        {
            var closed = new TaskCompletionSource();
            other.Closed += (_, _) => closed.TrySetResult();
            other.Hide();
            await closed.Task;
            if (open == other) open = null;
        }
        Opening?.Invoke();
        open = dialog;
        dialog.XamlRoot = over.XamlRoot;
        dialog.RequestedTheme = NightTheme.Current;
        try { return await dialog.ShowAsync(); }
        finally { if (open == dialog) open = null; }
    }

    /// <summary>Shows a panel that can be longer than the window.</summary>
    /// <param name="title">The title.</param>
    /// <param name="panel">The panel.</param>
    /// <param name="over">An element of the window.</param>
    /// <returns>A task that completes when the user has closed it.</returns>
    public static async Task ShowPanelAsync(string title, FrameworkElement panel, FrameworkElement over)
    {
        var dialog = new ContentDialog
        {
            Title = title, CloseButtonText = "Done", DefaultButton = ContentDialogButton.Close,
            Content = new ScrollViewer { Content = panel, Padding = new Thickness(0, 0, 16, 0), HorizontalScrollMode = ScrollMode.Disabled },
        };
        dialog.Resources["ContentDialogMaxWidth"] = 640.0;
        await ShowAsync(dialog, over);
    }

    /// <summary>Shows a message.</summary>
    /// <param name="title">The title.</param>
    /// <param name="text">The message.</param>
    /// <param name="over">An element of the window.</param>
    /// <returns>A task that completes when the user has closed it.</returns>
    public static async Task TellAsync(string title, string text, FrameworkElement over) => await ShowAsync(new ContentDialog
    {
        Title = title, Content = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap }, CloseButtonText = "Close",
        DefaultButton = ContentDialogButton.Close,
    }, over);
}
