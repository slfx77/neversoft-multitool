using Microsoft.UI.Xaml.Controls;
using Slfx77.Multitool.Core.Browsing;
using Slfx77.Multitool.WinUI.Workflows;

namespace NeversoftMultitool;

/// <summary>Retains a native view and its discovery callbacks, optionally passing the actual window-owned source.</summary>
/// <param name="Content">The retained control mounted by Explore.</param>
/// <param name="LoadFolder">The existing loose-folder entry point.</param>
/// <param name="LoadArchive">The existing archive entry point.</param>
/// <param name="ResetAsync">Stops and drains source-dependent presentation before resetting the view.</param>
/// <param name="LoadFolderWithSnapshot">Optional folder adapter receiving the window's leased snapshot.</param>
/// <param name="LoadArchiveWithSnapshot">Optional archive adapter receiving the same owner used by Explore.</param>
/// <param name="BindSource">Binds the current borrowed source and archive kind even when another pane already populated a shared catalog.</param>
internal sealed record ExploreView(UserControl Content, Func<string, Task> LoadFolder, Func<string, Task> LoadArchive,
    Func<Task> ResetAsync, Func<string, BrowserSnapshot, Task>? LoadFolderWithSnapshot = null,
    Func<string, BrowserSnapshot, Task>? LoadArchiveWithSnapshot = null,
    Action<BrowserSnapshot?, bool>? BindSource = null)
{
    /// <summary>Gets the adapter that supplies immutable pane/source status before work uses the leased snapshot.</summary>
    public Action<ScopedWindowWorkflowServices>? BindStatus { get; init; }

    /// <summary>Gets the adapter that borrows the existing workspace's complete source-action admission.</summary>
    public Action<IExploreSourceActions>? BindSourceActions { get; init; }

    /// <summary>Gets optional source-identified navigation through this workspace's existing window projection.</summary>
    public Action<Action<string, BrowserSnapshot>>? BindNavigation { get; init; }

    /// <summary>Gets the route whose pane shows this view as one of its tabs and the tab's selection; null for a view with its own route.</summary>
    public (string Route, Func<bool> Select)? Host { get; init; }
}
