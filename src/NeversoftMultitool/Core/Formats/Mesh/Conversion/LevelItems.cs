// SPDX-License-Identifier: 0BSD

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>The items that the goals and modes of the games since THPS4 put into a level. Their models are in a folder for each kind.</summary>
internal static class LevelItems
{
    private static readonly Dictionary<string, string> Labels = new(StringComparer.OrdinalIgnoreCase)
    {
        ["skate"] = "S-K-A-T-E letters",
        ["combo"] = "C-O-M-B-O letters",
        ["secret_tape"] = "Secret tape",
        ["classic_icon"] = "Classic mode icons",
        ["flags"] = "Capture the Flag"
    };

    // THPS3 names a model by its folder below Models, and each goal item has a model of its own.
    private static readonly Dictionary<string, (string Folder, string Label)> Thps3Items = new(StringComparer.OrdinalIgnoreCase)
    {
        ["letter_s"] = ("skate", "S-K-A-T-E letters"),
        ["letter_k"] = ("skate", "S-K-A-T-E letters"),
        ["letter_a"] = ("skate", "S-K-A-T-E letters"),
        ["letter_t"] = ("skate", "S-K-A-T-E letters"),
        ["letter_e"] = ("skate", "S-K-A-T-E letters"),
        ["secret_tape"] = ("secret_tape", "Secret tape"),
        ["deck_icon"] = ("deck_icon", "Deck icons"),
        ["stat_point"] = ("stat_point", "Stat points")
    };

    /// <summary>Finds the kind of item that a model is.</summary>
    /// <param name="model">The model's path below <c>models</c>.</param>
    /// <returns>The folder in lower case and what to call the items, or null when the model is not such an item.</returns>
    internal static (string Folder, string Label)? Find(string model) =>
        model.Split('\\', '/') is [var root, var folder, ..] && root.Equals("gameobjects", StringComparison.OrdinalIgnoreCase) &&
        Labels.TryGetValue(folder, out var label)
            ? (folder.ToLowerInvariant(), label)
            : null;

    /// <summary>Finds the kind of item that a THPS3 model is.</summary>
    /// <param name="model">The model's name, which is also its folder below <c>Models</c>.</param>
    /// <returns>The kind and what to call the items, or null when the model is not such an item.</returns>
    internal static (string Folder, string Label)? FindThps3(string model) =>
        Thps3Items.TryGetValue(model, out var item) ? item : null;
}
