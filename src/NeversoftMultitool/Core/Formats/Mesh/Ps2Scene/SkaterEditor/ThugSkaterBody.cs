// SPDX-License-Identifier: 0BSD

using System.Numerics;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Skeleton;
using NeversoftMultitool.Core.Formats.Texture;

namespace NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.SkaterEditor;

/// <summary>Builds skaters, townspeople and animals from their parts.</summary>
/// <param name="source">The game's files.</param>
internal sealed class ThugSkaterBody(ThugSkaterSource source)
{
    /// <summary>Builds someone into a model with a skeleton and no animation.</summary>
    /// <param name="recipe">What they are built from.</param>
    /// <param name="rig">The skeleton.</param>
    /// <param name="scale">The size of the whole and of single joints, or null for the stored one.</param>
    /// <param name="name">The name of the model.</param>
    /// <param name="graphic">The player's own graphic.</param>
    /// <param name="token">Cancels the work.</param>
    /// <exception cref="InvalidDataException">They have no visible parts.</exception>
    internal ThugSkaterModel Build(
        ThugSkaterRecipe recipe, Ps2Skeleton rig, ThugSkaterScale? scale, string name, Lazy<Ps2Texture> graphic, CancellationToken token)
    {
        var document = new ModelDocument { Name = name, SourceKind = ModelSourceKind.Ps2Scene, PreserveVertexNormals = true };
        var skeleton = Ps2SceneGeometryWriter.BuildPs2Skeleton(rig, Matrix4x4.CreateScale(scale?.Whole ?? Vector3.One));
        document.Skeletons.Add(skeleton);
        var skin = new ThugSkaterSkin(document, recipe, scale?.Apply(skeleton));

        var (parts, hidden) = source.ReadParts([.. recipe.Parts.Select(part => part.Mesh)], token);
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (part, scene) in recipe.Parts.Zip(parts))
        {
            token.ThrowIfCancellationRequested();
            var textures = new ThugSkaterTextures(source, part.Mesh);
            foreach (var picture in recipe.PicturesFor(part))
            {
                textures.Replace(picture.Old, () => source.ReadPicture(picture.New));
            }

            foreach (var logo in recipe.LogosFor(part))
            {
                textures.Replace(logo.Old, () => Thug2CreatedLogo.Fit(graphic.Value, source.ReadPicture(logo.Template), logo.Scale,
                    logo.IsTurned, logo.Board is null ? null : source.ReadPicture(logo.Board)));
            }

            skin.Append(part, Unique(names, ModelDocumentGeometryAdapter.ResolveQbName(part.Slot, $"part_{part.Slot:X8}")), scene, textures);
        }

        ModelDocumentGeometryAdapter.FinalizeTriangleCount(document);
        return document.TriangleCount > 0
            ? new ThugSkaterModel(document, recipe.Parts.Count, hidden)
            : throw new InvalidDataException("The skater has no visible parts.");
    }

    private static string Unique(HashSet<string> names, string name)
    {
        var unique = name;
        for (var number = 2; !names.Add(unique); number++)
        {
            unique = $"{name}_{number}";
        }

        return unique;
    }
}

/// <summary>A skater built into a model.</summary>
/// <param name="Document">The model.</param>
/// <param name="Parts">How many part files it uses.</param>
/// <param name="Hidden">How many faces other parts hide.</param>
internal sealed record ThugSkaterModel(ModelDocument Document, int Parts, int Hidden);
