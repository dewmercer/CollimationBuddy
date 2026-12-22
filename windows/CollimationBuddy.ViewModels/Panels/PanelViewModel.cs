// windows/CollimationBuddy.ViewModels/Panels/PanelViewModel.cs
// Purpose:
//   What all panels share: following the session, and commands that turn on and off with it.
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace CollimationBuddy.ViewModels.Panels;

/// <summary>
/// A panel over the session. Its properties are read straight from the session, so they are never out of date; when a
/// session property it shows changes, the panel announces that all its properties may have changed (an empty property
/// name). Lists keep their object while their content is the same, so the screen does not rebuild them. UI thread only.
/// </summary>
public abstract class PanelViewModel : ObservableObject, IDisposable
{
    /// <summary>The session properties the panel shows.</summary>
    private readonly HashSet<string> watched;

    /// <summary>The panel's commands, whose enabled state follows the session.</summary>
    private readonly List<IRelayCommand> commands = new();

    /// <summary>Follows a session.</summary>
    /// <param name="session">The session.</param>
    /// <param name="watched">The names of the session properties the panel shows.</param>
    private protected PanelViewModel(ScopeSession session, params string[] watched)
    {
        ArgumentNullException.ThrowIfNull(session);
        Session = session;
        this.watched = new HashSet<string>(watched);
        session.PropertyChanged += SessionChanged;
    }

    /// <summary>The session.</summary>
    private protected ScopeSession Session { get; }

    /// <summary>True once disposed.</summary>
    private protected bool IsDisposed { get; private set; }

    /// <summary>Stops following the session.</summary>
    public virtual void Dispose()
    {
        IsDisposed = true;
        Session.PropertyChanged -= SessionChanged;
        GC.SuppressFinalize(this);
    }

    /// <summary>A session property the panel shows has changed; called before the screen is told.</summary>
    /// <param name="property">Its name.</param>
    private protected virtual void OnSessionChanged(string property) { }

    /// <summary>Tells the screen to read everything again.</summary>
    private protected void Refresh()
    {
        if (IsDisposed) return;
        OnPropertyChanged(string.Empty);
        foreach (IRelayCommand command in commands) command.NotifyCanExecuteChanged();
    }

    /// <summary>Makes a command.</summary>
    /// <param name="action">What it does.</param>
    /// <param name="enabled">When it can; null means always.</param>
    /// <returns>The command.</returns>
    private protected RelayCommand Command(Action action, Func<bool>? enabled = null) =>
        Add(enabled is null ? new RelayCommand(action) : new RelayCommand(action, enabled));

    /// <summary>Keeps a command's enabled state up to date.</summary>
    /// <typeparam name="T">Its type.</typeparam>
    /// <param name="command">The command.</param>
    /// <returns>The same command.</returns>
    private protected T Add<T>(T command) where T : IRelayCommand
    {
        commands.Add(command);
        return command;
    }

    /// <summary>Replaces a list only when its content differs.</summary>
    /// <typeparam name="T">The item type.</typeparam>
    /// <param name="kept">The list shown until now.</param>
    /// <param name="now">What it should hold.</param>
    /// <returns>The list to show.</returns>
    private protected static IReadOnlyList<T> Keep<T>(ref IReadOnlyList<T> kept, IEnumerable<T> now)
    {
        T[] items = now.ToArray();
        if (!kept.SequenceEqual(items)) kept = items;
        return kept;
    }

    /// <summary>Passes on a change of the session.</summary>
    /// <param name="sender">The session.</param>
    /// <param name="e">Which property.</param>
    private void SessionChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is not { } name || !watched.Contains(name)) return;
        OnSessionChanged(name);
        Refresh();
    }
}
