// SPDX-License-Identifier: 0BSD

namespace NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.SkaterEditor;

/// <summary>Finds a skater's files in an unpacked PS2 copy of Underground or Underground 2.</summary>
/// <param name="root">The folder that holds the game's scripts.</param>
internal sealed class ThugSkaterFiles(string root)
{
    private const string SkinExtension = ".skin";
    private const string PictureExtension = ".png";

    private static readonly string[] Packages =
        ["", "pre/skaterparts/", "pre/casfiles/", "pre/skeletons/", "pre/anims/", "pre/unloadableanims/", "pre/netanims/", "pre/bits/"];

    internal string? Find(string place) =>
        Packages.Select(package => FileSystemAssetSource.FindRelativeFile(root, package + place)).FirstOrDefault(path => path is not null);

    internal string Require(params string[] places) => places.Select(Find).FirstOrDefault(path => path is not null)
        ?? throw new InvalidDataException($"The game's folder has no {places[0]}.");

    /// <summary>A part's model. Underground 2 keeps the one that can still be edited beside the one it draws.</summary>
    internal string Skin(string mesh) => Require(Stem(mesh) + ".iskin.ps2", Stem(mesh) + ".skin.ps2");

    /// <summary>The program that Underground 2 draws a part with, or null.</summary>
    internal string? Compiled(string mesh) => Find(Stem(mesh) + ".iskin.ps2") is null ? null : Find(Stem(mesh) + ".skin.ps2");

    /// <summary>The list of a part's faces that other parts can hide, or null.</summary>
    internal string? Removal(string mesh) => Find(Stem(mesh) + ".cas.ps2");

    /// <summary>A part's texture dictionary, or null.</summary>
    internal string? Textures(string mesh) => Find(Stem(mesh) + ".tex.ps2");

    /// <summary>A picture that the scripts name with or without its extension.</summary>
    internal string Picture(string name) => Require((name.EndsWith(PictureExtension, StringComparison.OrdinalIgnoreCase)
        ? name[..^PictureExtension.Length]
        : name) + ".img.ps2");

    private static string Stem(string mesh) => mesh.EndsWith(SkinExtension, StringComparison.OrdinalIgnoreCase)
        ? mesh[..^SkinExtension.Length]
        : throw new InvalidDataException($"The part '{mesh}' is not a skin.");
}
