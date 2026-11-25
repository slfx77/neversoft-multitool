// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Geom;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>
///     Resolves authored collision PREs in the selected loose install or root SKATE4.WAD.
///     The caller retains the filesystem; each read owns only its independent cursor.
///     No extracted file or other archive can complete a missing/ambiguous component.
/// </summary>
internal static class Thps4Ps2CollisionSources
{
    /// <summary>Dispatches both source forms through their exact owner proof without transferring ownership.</summary>
    /// <exception cref="OperationCanceledException">The caller cancelled the read or proof.</exception>
    internal static bool TryRead(
        AssetSource source, string sceneFileName, CancellationToken token,
        out Thps4Ps2LevelSources? composition,
        out IReadOnlyList<Thps4Ps2CollisionComponent>? components)
    {
        composition = null;
        components = null;
        token.ThrowIfCancellationRequested();
        try
        {
            if (!Path.GetFileName(source.EntryName).Equals(
                    Path.GetFileName(sceneFileName), StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            if (source is ArchiveAssetSource archive)
            {
                return TryReadArchive(archive, token, out composition, out components);
            }

            if (!CollisionOverlayResolver.TryReadThps4Ps2Collision(
                    source, sceneFileName, token, out var loose, out components) || loose == null)
            {
                return false;
            }

            composition = Thps4Ps2LevelSources.FromLoose(loose.Composition, source);
            return true;
        }
        catch (Exception ex) when (Thps4Ps2LevelSources.IsInputFailure(ex))
        {
            composition = null;
            components = null;
            return false;
        }
    }

    /// <summary>
    ///     Publishes only a complete main and optional editor-shell proof. Package
    ///     data is detached before parsing, and retained components contain no cursors.
    /// </summary>
    /// <exception cref="OperationCanceledException">The caller cancelled the read or proof.</exception>
    /// <exception cref="InvalidDataException">An owned payload is malformed or exceeds a byte-array extent.</exception>
    private static bool TryReadArchive(
        ArchiveAssetSource source, CancellationToken token,
        out Thps4Ps2LevelSources? composition,
        out IReadOnlyList<Thps4Ps2CollisionComponent>? components)
    {
        composition = null;
        components = null;
        token.ThrowIfCancellationRequested();
        var resolved = Thps4Ps2LevelSources.FromArchive(source, token);
        if (resolved == null
            || Find(source.Backend, "scripts/levels.qb", token) is not { } manifest
            || !Thps4Ps2LevelManifest.TryReadCollisionOwner(
                Read(manifest, token), resolved.Definition, out var packageName, token)
            || Find(source.Backend, "pre/" + packageName, token) is not { } mainPackage)
        {
            return false;
        }

        var definition = resolved.Definition;
        var main = CollisionOverlayResolver.ReadThps4Ps2CollisionComponent(
            definition.LevelName, Read(source, token), Read(mainPackage, token),
            mainPackage.EntryName, definition.OuterShellName != null, token);
        if (main == null)
        {
            return false;
        }

        var parsed = new List<Thps4Ps2CollisionComponent>(2) { main };
        if (definition.OuterShellName is { } shellName)
        {
            if (resolved.Shell is not ArchiveAssetSource shell
                || Find(source.Backend, $"pre/{shellName}col.pre", token) is not { } shellPackage)
            {
                return false;
            }

            var component = CollisionOverlayResolver.ReadThps4Ps2CollisionComponent(
                shellName, Read(shell, token), Read(shellPackage, token), shellPackage.EntryName, false, token);
            if (component == null)
            {
                return false;
            }

            parsed.Add(component);
        }

        token.ThrowIfCancellationRequested();
        composition = resolved;
        components = parsed;
        return true;
    }

    /// <summary>Returns one exact, internally stored occurrence; WAD NO_WAD references are not payloads.</summary>
    private static ArchiveAssetSource? Find(ArchiveAssetBackend backend, string path, CancellationToken token)
    {
        ArchiveEntry? found = null;
        foreach (var entry in backend.Entries)
        {
            token.ThrowIfCancellationRequested();
            if (!entry.FullName.Replace('\\', '/').Trim('/').Equals(path, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (found != null)
            {
                return null;
            }

            found = entry;
        }

        return found is { Size: > 0, IsCompressed: false } ? new ArchiveAssetSource(backend, found) : null;
    }

    /// <summary>Materializes only the selected member, checking cancellation between bounded reads.</summary>
    private static byte[] Read(ArchiveAssetSource source, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (source.Entry.Size is <= 0 || source.Entry.Size > Array.MaxLength)
        {
            throw new InvalidDataException("THPS4 collision input exceeds the supported byte-array extent.");
        }

        using var stream = source.OpenRead(token);
        var bytes = new byte[checked((int)source.Entry.Size)];
        for (var offset = 0; offset < bytes.Length;)
        {
            token.ThrowIfCancellationRequested();
            var count = Math.Min(64 * 1024, bytes.Length - offset);
            stream.ReadExactly(bytes.AsSpan(offset, count));
            offset += count;
        }

        token.ThrowIfCancellationRequested();
        return bytes;
    }
}
