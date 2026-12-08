// SPDX-License-Identifier: 0BSD
using System.Numerics;
using System.Text.Json;
using System.Text.Json.Nodes;
using NeversoftMultitool.Core.Formats.Mesh.Psx;
using SharedModelDocument = Slfx77.Multitool.Core.Models.ModelDocument;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>
///     The parts of sprite corner admission that concern a whole document: the build's expansion constants, which
///     travel in the packet scene's extras, and the placement of the nodes that draw sprite meshes.
/// </summary>
/// <remarks>
///     The game expands sprite corners only for an item it draws unrotated. An emitted node that turns or scales a
///     sprite mesh, for example a rotated trigger placement, is therefore refused, and the scene that results places
///     every sprite mesh by a translation alone.
/// </remarks>
internal static class PsxSpriteCornerScene
{
    /// <summary>
    ///     The scene extras entry that holds the build's sprite expansion constants, in a v3 or a v4 packet scene. Its
    ///     name dates from when only v4 sprites were drawn.
    /// </summary>
    internal const string ExtrasKey = "neversoftPsxV4SpriteExpansion";

    /// <summary>Version 2 carries the row-0 stretch as a numerator and a denominator; version 1 carried PixelAspectX and Y.</summary>
    private const int Version = 2;

    /// <summary>Checks an emitted document's sprite primitives, expansion constants and sprite node placements.</summary>
    /// <param name="document">The emitted document.</param>
    /// <param name="revision">The source revision of the packet scene being built.</param>
    /// <param name="token">Cancels between primitives and nodes.</param>
    /// <returns>A capability reason, or null when the document has no sprite primitive or every one can be drawn.</returns>
    internal static string? SourceReason(ModelDocument document, ushort revision, CancellationToken token)
    {
        HashSet<int>? spriteMeshes = null;
        for (var meshIndex = 0; meshIndex < document.Meshes.Count; meshIndex++)
        {
            foreach (var primitive in document.Meshes[meshIndex].Primitives)
            {
                token.ThrowIfCancellationRequested();
                if (PsxSpriteCornerStreams.SourceReason(primitive, revision) is { } reason)
                {
                    return reason;
                }

                if (PsxSpriteCornerStreams.HasSources(primitive))
                {
                    (spriteMeshes ??= []).Add(meshIndex);
                }
            }
        }

        if (spriteMeshes is null)
        {
            return null;
        }

        if (document.NativeSource is not PsxNativeSource { EngineProfile.SpriteExpansion: not null })
        {
            return PsxSpriteCornerAdmission.MissingExpansionReason;
        }

        var parents = new int[document.Nodes.Count];
        Array.Fill(parents, -1);
        for (var index = 0; index < parents.Length; index++)
        {
            foreach (var child in document.Nodes[index].ChildNodeIndices)
            {
                if ((uint)child < (uint)parents.Length)
                {
                    parents[child] = index;
                }
            }
        }

        for (var index = 0; index < parents.Length; index++)
        {
            token.ThrowIfCancellationRequested();
            var node = document.Nodes[index];
            if (node.MeshIndex is not { } mesh || !spriteMeshes.Contains(mesh))
            {
                continue;
            }

            var world = node.Transform;
            var steps = 0;
            for (var parent = parents[index]; parent >= 0 && steps++ < parents.Length; parent = parents[parent])
            {
                world *= document.Nodes[parent].Transform;
            }

            if (!IsTranslation(world))
            {
                return $"Node '{node.Name}' places a sprite mesh turned or scaled; the game expands sprite corners " +
                       "only for an item it draws unrotated.";
            }
        }

        return null;
    }

    /// <summary>Adds the build's expansion constants to the extras of a scene that holds sprite primitives.</summary>
    /// <param name="extras">The scene extras being built.</param>
    /// <param name="document">The emitted document, after <see cref="SourceReason" /> has accepted it.</param>
    /// <exception cref="InvalidDataException">The document has sprite primitives and no expansion constants.</exception>
    internal static void AddExtras(JsonObject extras, ModelDocument document)
    {
        if (!document.Meshes.Exists(static mesh =>
                mesh.Primitives.Exists(static primitive => PsxSpriteCornerStreams.HasSources(primitive))))
        {
            return;
        }

        var expansion = (document.NativeSource as PsxNativeSource)?.EngineProfile.SpriteExpansion ??
                        throw new InvalidDataException("A PS1 sprite scene lost its expansion constants.");
        extras[ExtrasKey] = new JsonObject
        {
            ["version"] = Version,
            ["r11"] = expansion.R11,
            ["rowZeroNumerator"] = expansion.RowZeroNumerator,
            ["rowZeroDenominator"] = expansion.RowZeroDenominator
        };
    }

    /// <summary>Reads the expansion constants a packet scene carries.</summary>
    /// <param name="scene">The immutable scene.</param>
    /// <returns>The constants, or null when the scene carries none.</returns>
    /// <exception cref="InvalidDataException">The entry is malformed or outside the form the corner rule holds for.</exception>
    internal static PsxSpriteExpansion? ReadScene(SharedModelDocument scene)
    {
        if (scene.ExtrasJson is null)
        {
            return null;
        }

        using var json = JsonDocument.Parse(scene.ExtrasJson);
        if (!json.RootElement.TryGetProperty(ExtrasKey, out var entry))
        {
            return null;
        }

        if (entry.ValueKind != JsonValueKind.Object || !TryRead(entry, "version", out var version) ||
            version != Version || !TryRead(entry, "r11", out var r11) ||
            !TryRead(entry, "rowZeroNumerator", out var numerator) ||
            !TryRead(entry, "rowZeroDenominator", out var denominator))
        {
            throw new InvalidDataException("The sprite expansion constants of a PS1 packet scene are malformed.");
        }

        if (r11 <= 0 || numerator <= 0 || denominator <= 0)
        {
            throw new InvalidDataException(
                "The sprite expansion constants of a PS1 packet scene are outside the form the corner rule holds for.");
        }

        return new PsxSpriteExpansion(r11, numerator, denominator);
    }

    /// <summary>Validates a packet scene's expansion constants and sprite node placements.</summary>
    /// <param name="scene">The immutable scene.</param>
    /// <param name="revision">The scene's source revision.</param>
    /// <param name="token">Cancels between meshes and nodes.</param>
    /// <exception cref="InvalidDataException">
    ///     The scene carries expansion constants without being a v3 or v4 scene with sprite primitives, lacks them
    ///     while holding sprite primitives, or places a sprite mesh by more than a translation.
    /// </exception>
    /// <remarks>The streams of each sprite primitive are validated with its packet streams.</remarks>
    internal static void ValidateScene(SharedModelDocument scene, ushort revision, CancellationToken token)
    {
        var expansion = ReadScene(scene);
        if (!PsxSpriteCornerStreams.IsEstablishedRevision(revision))
        {
            if (expansion is not null)
            {
                throw new InvalidDataException("Sprite expansion constants belong to a PSX v3 or v4 packet scene.");
            }

            return;
        }

        var spriteMeshes = new bool[scene.Meshes.Count];
        var sprites = false;
        for (var meshIndex = 0; meshIndex < spriteMeshes.Length; meshIndex++)
        {
            token.ThrowIfCancellationRequested();
            spriteMeshes[meshIndex] = scene.Meshes[meshIndex].Primitives
                .Any(static primitive => PsxSpriteCornerStreams.IsDeclared(primitive));
            sprites |= spriteMeshes[meshIndex];
        }

        if (sprites != (expansion is not null))
        {
            throw new InvalidDataException(
                "A PSX v3 or v4 packet scene carries sprite expansion constants exactly when it holds sprite primitives.");
        }

        if (!sprites)
        {
            return;
        }

        var parents = new int[scene.Nodes.Count];
        Array.Fill(parents, -1);
        for (var index = 0; index < parents.Length; index++)
        {
            foreach (var child in scene.Nodes[index].Children)
            {
                if ((uint)child < (uint)parents.Length)
                {
                    parents[child] = index;
                }
            }
        }

        for (var index = 0; index < parents.Length; index++)
        {
            token.ThrowIfCancellationRequested();
            var node = scene.Nodes[index];
            if (node.MeshIndex is not { } mesh || (uint)mesh >= (uint)spriteMeshes.Length || !spriteMeshes[mesh])
            {
                continue;
            }

            var world = node.LocalTransform;
            var steps = 0;
            for (var parent = parents[index]; parent >= 0 && steps++ < parents.Length; parent = parents[parent])
            {
                world *= scene.Nodes[parent].LocalTransform;
            }

            if (!IsTranslation(world))
            {
                throw new InvalidDataException("A PS1 sprite primitive requires a node that only translates it.");
            }
        }
    }

    /// <summary>Whether a row-vector matrix moves positions without turning or scaling them.</summary>
    private static bool IsTranslation(Matrix4x4 matrix) =>
        matrix is
        {
            M11: 1f, M12: 0f, M13: 0f, M14: 0f,
            M21: 0f, M22: 1f, M23: 0f, M24: 0f,
            M31: 0f, M32: 0f, M33: 1f, M34: 0f,
            M44: 1f
        } && float.IsFinite(matrix.M41) && float.IsFinite(matrix.M42) && float.IsFinite(matrix.M43);

    private static bool TryRead(JsonElement entry, string name, out int value)
    {
        value = 0;
        return entry.TryGetProperty(name, out var property) && property.ValueKind == JsonValueKind.Number &&
               property.TryGetInt32(out value);
    }
}
