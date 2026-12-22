// SPDX-License-Identifier: 0BSD
using Slfx77.Multitool.Core.Localization;
using Slfx77.Multitool.WinUI.Dialogs;

namespace NeversoftMultitool;

/// <summary>Lists the keys the window, the Files page and the level previews handle.</summary>
internal static class KeyboardShortcutList
{
    /// <summary>Lists the shortcuts in display order, for Shared's shortcuts window.</summary>
    /// <param name="language">The window's display language.</param>
    /// <returns>The help key, then the keys of Files, the level previews and the file contents view.</returns>
    internal static IReadOnlyList<ShortcutEntry> Create(DisplayLanguage language)
    {
        var files = Text("KeyboardShortcuts.Files");
        var levels = Text("KeyboardShortcuts.Levels");
        var contents = Text("KeyboardShortcuts.Contents");
        return
        [
            new(Text("KeyboardShortcuts.Help"), "F1", Text("KeyboardShortcuts.Open")),
            new(files, "Alt+Up", Text("KeyboardShortcuts.Files.Up")),
            new(files, "Enter", Text("KeyboardShortcuts.Files.Open")),
            new(levels, "W, A, S, D", Text("KeyboardShortcuts.Levels.Move")),
            new(levels, "Q / E", Text("KeyboardShortcuts.Levels.Vertical")),
            new(levels, "F", Text("KeyboardShortcuts.Levels.FlyWalk")),
            new(levels, "Home / R", Text("KeyboardShortcuts.Levels.Fit")),
            new(levels, "P", Text("KeyboardShortcuts.Levels.CopyPose")),
            new(levels, Text("KeyboardShortcuts.Levels.DragKeys"), Text("KeyboardShortcuts.Levels.Drag")),
            new(levels, Text("KeyboardShortcuts.Levels.WheelKeys"), Text("KeyboardShortcuts.Levels.Wheel")),
            new(contents, "Ctrl+F", Text("KeyboardShortcuts.Contents.Find")),
            new(contents, "Enter", Text("KeyboardShortcuts.Contents.Enter"))
        ];

        string Text(string key) => language.GetString(key);
    }
}
