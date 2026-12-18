// SPDX-License-Identifier: 0BSD

using System.Numerics;
using NeversoftMultitool.Core.Formats.Animation;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Geom;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Townspeople;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>
///     Puts the people and animals of a THPS3, THPS4, Underground or Underground 2 level where its nodes have them, each one as they
///     are when the level begins.
/// </summary>
internal sealed class LevelPeople
{
    /// <summary>How the names of everything that belongs to a person or an animal begin.</summary>
    internal const string Prefix = "person__";

    private readonly ModelDocument _document;
    private readonly Matrix4x4 _scale;
    private readonly Dictionary<(string Name, int? Texture, ModelAlphaMode Mode, float Cutoff, Vector4 Colour), int> _materials = [];
    private readonly Dictionary<(object Look, SkaAnimation? Clip, float Moment), int> _meshes = [];

    private LevelPeople(ModelDocument document, float scale)
    {
        _document = document;
        _scale = Matrix4x4.CreateScale(scale);
    }

    /// <summary>Starts putting people into a level.</summary>
    /// <param name="document">The level.</param>
    /// <param name="scale">How much larger the document is than the game.</param>
    internal static LevelPeople Into(ModelDocument document, float scale) => new(document, scale);

    /// <summary>Adds the people to a level, with a switch for all of them and one for those that are not there from the start.</summary>
    /// <param name="document">The level.</param>
    /// <param name="nodes">The level's nodes.</param>
    /// <param name="level">The level's scene.</param>
    /// <param name="token">Cancels the work.</param>
    /// <param name="scale">How much larger the document is than the game.</param>
    internal static void Append(ModelDocument document, LevelNodes nodes, AssetSource level, CancellationToken token, float scale = 1)
    {
        using var town = nodes.People.Count == 0 ? null : TryOpen(level, nodes, token);
        if (town is null || !AddSwitches(document, nodes, "Pedestrian"))
        {
            return;
        }

        // Those who are there from the start choose their clothes first, so a switch does not change how they look.
        var people = new LevelPeople(document, scale);
        foreach (var person in nodes.People.Where(person => nodes.IsThere(person.Gates)).OrderBy(static person => !person.Gates.IsCreatedAtStart))
        {
            token.ThrowIfCancellationRequested();
            people.TryAdd(town, person, token);
        }

        ModelDocumentGeometryAdapter.FinalizeTriangleCount(document);
    }

    /// <summary>Adds a switch for all the people and animals, and one for each kind of those that are not there from the start.</summary>
    /// <param name="document">The level.</param>
    /// <param name="nodes">The level's nodes.</param>
    /// <param name="classes">The classes of their nodes.</param>
    /// <returns>Whether the viewer wants to see them.</returns>
    internal static bool AddSwitches(ModelDocument document, LevelNodes nodes, string classes)
    {
        document.VisibilityGroups.Add(new ModelVisibilityGroup
        {
            Id = LevelNodes.PeopleId,
            Label = "People and animals",
            DefaultEnabled = true,
            IsEnabled = nodes.ShowsPeople,
            Source = ModelVisibilityGroupSource.TriggerCondition,
            SourceReference = $"nodes of the class {classes} ({nodes.People.Count} nodes)"
        });
        nodes.AddSwitches(document, nodes.People.Select(static person => person.Gates));
        return nodes.ShowsPeople;
    }

    private static Town? TryOpen(AssetSource level, LevelNodes nodes, CancellationToken token)
    {
        try
        {
            return Town.TryOpen(level, nodes.HasAtStart, token);
        }
        catch (Exception failure) when (Thps4Ps2LevelSources.IsInputFailure(failure))
        {
            return null;
        }
    }

    // A level without one of its people is still worth showing.
    private void TryAdd(Town town, LevelPerson person, CancellationToken token)
    {
        try
        {
            if (town.Meet(person) is { } figure)
            {
                // Animals of one kind share a model, so it has the name of the kind.
                Add(figure, name => town.Build(figure, name, token), Path.GetFileNameWithoutExtension(person.Skin) ?? person.Name,
                    person.Name, person.Place);
            }
        }
        catch (Exception failure) when (Thps4Ps2LevelSources.IsInputFailure(failure))
        {
            // The game's files lack something for this one.
        }
    }

    /// <summary>Puts someone in the level. Those who look and do the same share one model.</summary>
    /// <param name="figure">What they look like and do.</param>
    /// <param name="build">Builds their model, without a skeleton, under a name.</param>
    /// <param name="kind">The name of the model when it is built.</param>
    /// <param name="name">Their own name.</param>
    /// <param name="place">Where they stand and how they are turned, in the game's units.</param>
    internal void Add(Town.Figure figure, Func<string, ModelDocument> build, string kind, string name, Matrix4x4 place) =>
        Add((figure.Look, figure.Clip, figure.Moment), build, kind, name, Matrix4x4.CreateScale(figure.Size) * place);

    /// <summary>Puts someone in the level. Those who look and do the same share one model.</summary>
    /// <param name="look">What tells them from others, what they do, and when, as a share of the animation's length.</param>
    /// <param name="build">Builds their model, without a skeleton, under a name.</param>
    /// <param name="kind">The name of the model when it is built.</param>
    /// <param name="name">Their own name.</param>
    /// <param name="place">Where they stand and how they are turned, in the game's units.</param>
    internal void Add((object Look, SkaAnimation? Clip, float Moment) look, Func<string, ModelDocument> build, string kind, string name,
        Matrix4x4 place)
    {
        var mesh = AddMesh(look, build, Prefix + kind);
        ModelDocumentGeometryAdapter.AddMeshNode(_document, Prefix + name, mesh, place * _scale);
    }

    private int AddMesh((object Look, SkaAnimation? Clip, float Moment) key, Func<string, ModelDocument> build, string name)
    {
        if (_meshes.TryGetValue(key, out var known))
        {
            return known;
        }

        var model = build(name);
        var materials = model.Materials.ConvertAll(material => AddMaterial(model, material));
        var mesh = new ModelMesh { Name = name };
        mesh.Primitives.AddRange(model.Meshes.SelectMany(static part => part.Primitives)
            .Select(primitive => primitive.WithMaterialIndex(materials[primitive.MaterialIndex])));
        _document.Meshes.Add(mesh);
        return _meshes[key] = _document.Meshes.Count - 1;
    }

    private int AddMaterial(ModelDocument model, RenderMaterial material)
    {
        int? texture = null;
        if (material.TextureIndex is { } index)
        {
            var picture = model.Textures[index];
            texture = ModelDocumentGeometryAdapter.AddTexture(_document, Prefix + picture.Name, picture.PngBytes!, picture.NativeChecksum,
                picture.WrapU, picture.WrapV, distinguishChecksumVariantsByContent: true);
        }

        var key = (material.Name, texture, material.AlphaMode, material.AlphaCutoff, material.BaseColor);
        if (!_materials.TryGetValue(key, out var known))
        {
            var own = new RenderMaterial
            {
                Name = Prefix + material.Name,
                BaseColor = material.BaseColor,
                TextureIndex = texture,
                AlphaMode = material.AlphaMode,
                AlphaCutoff = material.AlphaCutoff,
                DoubleSided = material.DoubleSided,
                Unlit = material.Unlit
            };
            own.NativeMetadata.AddRange(material.NativeMetadata);
            _materials[key] = known = ModelDocumentGeometryAdapter.AddMaterial(_document, own);
        }

        return known;
    }
}
