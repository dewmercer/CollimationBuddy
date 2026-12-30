// windows/CollimationBuddy.App/Views/SettingsView.xaml.cs
// Purpose:
//   The telescope, observing, collimation, recording and display settings.
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

using CollimationBuddy.App.Services;
using CollimationBuddy.Core;
using CollimationBuddy.ViewModels;
using CollimationBuddy.ViewModels.Panels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace CollimationBuddy.App.Views;

/// <summary>The settings panel.</summary>
public sealed partial class SettingsView : UserControl
{
    /// <summary>The session.</summary>
    private readonly ScopeSession session;

    /// <summary>True while the controls are being set, so their changes are not the user's.</summary>
    private bool isUpdating;

    /// <summary>Creates the panel.</summary>
    /// <param name="session">The session it shows.</param>
    public SettingsView(ScopeSession session)
    {
        this.session = session;
        Settings = new SettingsViewModel(session);
        InitializeComponent();
        Settings.PropertyChanged += (_, _) => Update();
        Update();
    }

    /// <summary>Raised when the user wants to show where the screws are on the picture.</summary>
    internal event Action? PlaceScrewsAsked;

    /// <summary>What the panel shows.</summary>
    internal SettingsViewModel Settings { get; }

    /// <summary>Shows the choices.</summary>
    private void Update()
    {
        isUpdating = true;
        try
        {
            if (Profile.ItemsSource != Settings.Profiles) Profile.ItemsSource = Settings.Profiles;
            Profile.SelectedItem = Settings.SelectedProfile;
            Delete.Visibility = Show.If(Settings.DeleteProfileCommand.CanExecute(null));
            ClearScrews.Visibility = Show.If(Settings.ClearCalibrationCommand.CanExecute(null));
            (Settings.ObservingMode == ObservingMode.Night ? Night : Day).IsChecked = true;
            (Settings.Tolerance switch
            {
                CollimationTolerance.Strict => Strict,
                CollimationTolerance.Relaxed => Relaxed,
                _ => Standard,
            }).IsChecked = true;
        }
        finally { isUpdating = false; }
    }

    /// <summary>The user chose a telescope.</summary>
    /// <param name="sender">The list.</param>
    /// <param name="e">Unused.</param>
    private void OnProfile(object sender, SelectionChangedEventArgs e)
    {
        if (!isUpdating) Settings.SelectedProfile = Profile.SelectedItem as ProfileSummary;
    }

    /// <summary>The user chose night or day.</summary>
    /// <param name="sender">The choice.</param>
    /// <param name="e">Unused.</param>
    private void OnObserving(object sender, RoutedEventArgs e)
    {
        if (!isUpdating) Settings.ObservingMode = ReferenceEquals(sender, Night) ? ObservingMode.Night : ObservingMode.Day;
    }

    /// <summary>The user chose a tolerance.</summary>
    /// <param name="sender">The choice.</param>
    /// <param name="e">Unused.</param>
    private void OnTolerance(object sender, RoutedEventArgs e)
    {
        if (isUpdating) return;
        Settings.Tolerance = ReferenceEquals(sender, Strict) ? CollimationTolerance.Strict
            : ReferenceEquals(sender, Relaxed) ? CollimationTolerance.Relaxed : CollimationTolerance.Standard;
    }

    /// <summary>Asks for the name of a new telescope.</summary>
    /// <param name="sender">The button.</param>
    /// <param name="e">Unused.</param>
    private async void OnNewProfile(object sender, RoutedEventArgs e)
    {
        var name = new TextBox { Header = "Name", MaxLength = 60 };
        var content = new StackPanel { Spacing = 12 };
        content.Children.Add(Text(SettingsViewModel.NewProfileText));
        content.Children.Add(name);
        var dialog = new ContentDialog
        {
            Title = "New Profile", Content = content, PrimaryButtonText = "Create", CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary, IsPrimaryButtonEnabled = false,
        };
        Settings.NewProfileName = "";
        name.TextChanged += (_, _) =>
        {
            Settings.NewProfileName = name.Text;
            dialog.IsPrimaryButtonEnabled = Settings.CreateProfileCommand.CanExecute(null);
        };
        if (await Dialogs.ShowAsync(dialog, this) == ContentDialogResult.Primary && Settings.CreateProfileCommand.CanExecute(null))
            Settings.CreateProfileCommand.Execute(null);
    }

    /// <summary>Deletes the telescope after asking.</summary>
    /// <param name="sender">The button.</param>
    /// <param name="e">Unused.</param>
    private async void OnDeleteProfile(object sender, RoutedEventArgs e)
    {
        Guid? asked = Settings.SelectedProfile?.Id;
        var dialog = new ContentDialog
        {
            Title = Settings.DeleteQuestion, Content = Text(SettingsViewModel.DeleteText), PrimaryButtonText = "Delete", CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
        };
        if (await Dialogs.ShowAsync(dialog, this) == ContentDialogResult.Primary && asked == Settings.SelectedProfile?.Id
            && Settings.DeleteProfileCommand.CanExecute(null))
            Settings.DeleteProfileCommand.Execute(null);
    }

    /// <summary>Opens the folder with the recordings.</summary>
    /// <param name="sender">The button.</param>
    /// <param name="e">Unused.</param>
    private async void OnOpenRecordings(object sender, RoutedEventArgs e)
    {
        try
        {
            string folder = AppServices.RecordingsFolder;
            await Task.Run(() => Directory.CreateDirectory(folder)); // there is none before the first recording
            using var _ = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(folder) { UseShellExecute = true });
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            await Dialogs.TellAsync("Recordings", "The folder could not be opened. " + error.Message, this);
        }
    }

    /// <summary>Lets the user show where the screws are.</summary>
    /// <param name="sender">The button.</param>
    /// <param name="e">Unused.</param>
    private void OnPlaceScrews(object sender, RoutedEventArgs e) => PlaceScrewsAsked?.Invoke();

    /// <summary>Shows the history.</summary>
    /// <param name="sender">The button.</param>
    /// <param name="e">Unused.</param>
    private async void OnHistory(object sender, RoutedEventArgs e)
    {
        var view = new HistoryView(session);
        try { await Dialogs.ShowPanelAsync("History", view, this); }
        finally { view.History.Dispose(); }
    }

    /// <summary>Shows the help.</summary>
    /// <param name="sender">The button.</param>
    /// <param name="e">Unused.</param>
    private async void OnHelp(object sender, RoutedEventArgs e) => await Dialogs.ShowPanelAsync("How to Collimate", new HelpView(), this);

    /// <summary>Shows the About box.</summary>
    /// <param name="sender">The button.</param>
    /// <param name="e">Unused.</param>
    private async void OnAbout(object sender, RoutedEventArgs e) => await Dialogs.ShowPanelAsync("About", new AboutView(Settings.Version), this);

    /// <summary>A text for a dialog.</summary>
    /// <param name="text">The text.</param>
    /// <returns>The element.</returns>
    private static TextBlock Text(string text) => new() { Text = text, Style = (Style)Application.Current.Resources["BodyText"] };
}
