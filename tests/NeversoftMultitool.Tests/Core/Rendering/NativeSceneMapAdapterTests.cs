// SPDX-License-Identifier: 0BSD

using System.Numerics;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Rendering;
using NeversoftMultitool.Core.Rendering.Level2d;
using Slfx77.Multitool.Core.Inspection;
using Slfx77.Multitool.Core.Maps;
using Slfx77.Multitool.Core.Models;
using Slfx77.Multitool.Core.Presentation;
using SharedModelDocument = Slfx77.Multitool.Core.Models.ModelDocument;

namespace NeversoftMultitool.Tests.Core.Rendering;

/// <summary>Checks explicit geometry-preview frames and their source-bound Shared focus exchange.</summary>
public sealed class NativeSceneMapAdapterTests
{
    private const string Identity = "archive:17!/occurrence:3/same.model";
    private const string PreviewUnitId = "nmt.preview-unit";

    /// <summary>Known normalized readers expose their existing X/Z coordinates without scaling or applying a root twice.</summary>
    /// <param name="kind">The original NMT source recipe.</param>
    /// <param name="format">The exact Shared document family emitted by that recipe.</param>
    [Theory]
    [InlineData(ModelSourceKind.Ddm, "DDM")]
    [InlineData(ModelSourceKind.RenderWareDff, "DFF")]
    [InlineData(ModelSourceKind.Psx, "PSX")]
    [InlineData(ModelSourceKind.GbaModel, "GBA")]
    [InlineData(ModelSourceKind.XbxScene, "THUG2 park")]
    [InlineData(ModelSourceKind.XbxScene, Thps4PcParkSceneAdapter.SourceFormat)]
    public void KnownFamiliesProjectTheUnscaledPreviewPlane(ModelSourceKind kind, string format)
    {
        var document = Document(format);
        var node = document.Nodes[0];
        var primitive = document.Meshes[0].Primitives[0];
        var originalVertices = primitive.Vertices.ToArray();
        var coordinates = Assert.IsType<MapCoordinateSpace>(NativeSceneMapAdapter.Create(kind, document, 0));

        Assert.Equal(Identity, coordinates.WorldId);
        Assert.Equal("scene:0", coordinates.CellId);
        Assert.Equal(PreviewUnitId, coordinates.Units);
        Assert.True(coordinates.HasWorldMapping);
        Assert.Equal(Vector3.Zero, coordinates.WorldOrigin);
        Assert.Equal(Vector3.UnitX, coordinates.HorizontalAxis);
        Assert.Equal(Vector3.UnitZ, coordinates.VerticalAxis);
        Assert.True(coordinates.TryFromWorld(new Vector3(7, 113, -11), out var projected));
        Assert.Equal(new MapPoint(7, -11), projected);
        Assert.True(coordinates.TryToWorld(projected, out var planar));
        Assert.Equal(new Vector3(7, 0, -11), planar);

        var unknown = new SceneUnits(.125);
        var unknownDocument = Document(format, units: unknown);
        var unknownCoordinates = Assert.IsType<MapCoordinateSpace>(
            NativeSceneMapAdapter.Create(kind, unknownDocument, 0));
        Assert.Equal(PreviewUnitId, unknownCoordinates.Units);
        Assert.True(coordinates.HasSameFrame(unknownCoordinates));
        Assert.Same(unknown, unknownDocument.Units);
        Assert.Null(document.Units);
        Assert.Null(document.SourceBasis);
        Assert.Same(node, document.Nodes[0]);
        Assert.Equal(Matrix4x4.CreateTranslation(31, 41, 59), node.LocalTransform);
        Assert.Same(primitive, document.Meshes[0].Primitives[0]);
        Assert.Equal(originalVertices, primitive.Vertices);
    }

    /// <summary>Equal display names never merge source occurrences, scene ordinals or independent level-picture pixels.</summary>
    [Fact]
    public void RepeatedNamesKeepIndependentSourceSceneAndRasterFrames()
    {
        var document = Document("GBA");
        var repeated = Document("GBA", "archive:17!/occurrence:4/same.model");
        var first = Assert.IsType<MapCoordinateSpace>(NativeSceneMapAdapter.Create(ModelSourceKind.GbaModel, document, 0));
        var otherScene = Assert.IsType<MapCoordinateSpace>(
            NativeSceneMapAdapter.Create(ModelSourceKind.GbaModel, document, 1));
        var otherOccurrence = Assert.IsType<MapCoordinateSpace>(
            NativeSceneMapAdapter.Create(ModelSourceKind.GbaModel, repeated, 0));
        var domain = Domain(document);
        var raster = Level2DMapAdapter.CreateDocument(domain, Identity, [Level2DLayer.Art], Level2DLayer.Art, null);
        var camera = Camera(true);
        var focus = new MapFocus(domain, first, new MapPoint(-8, 7));

        Assert.Equal(document.Name, repeated.Name);
        Assert.Equal(document.Scenes[0].Name, document.Scenes[1].Name);
        Assert.Equal(Identity, first.WorldId);
        Assert.Equal("archive:17!/occurrence:4/same.model", otherOccurrence.WorldId);
        Assert.Equal("scene:1", otherScene.CellId);
        Assert.False(raster.Coordinates.HasWorldMapping);
        Assert.Equal("Pixel", raster.Coordinates.Units);
        foreach (var alternative in new[] { otherScene, otherOccurrence, raster.Coordinates })
        {
            Assert.False(first.HasSameFrame(alternative));
            Assert.False(focus.TryApplyToCamera(domain, alternative, camera, out var rejected));
            Assert.Same(camera, rejected);
        }
    }

    /// <summary>Map movement returns the original selected occurrence and translates X/Z while retaining camera height and appearance.</summary>
    /// <param name="perspective">Whether the original lens is perspective rather than authored orthographic.</param>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void FocusRoundTripRetainsOccurrenceAndCameraState(bool perspective)
    {
        var document = Document("DDM");
        var coordinates = Assert.IsType<MapCoordinateSpace>(NativeSceneMapAdapter.Create(ModelSourceKind.Ddm, document, 0));
        var domain = Domain(document);
        var selected = new InspectionTarget(domain, 1);
        var otherOccurrence = new InspectionTarget(domain, 0);
        var camera = Camera(perspective);
        Assert.True(MapFocus.TryCreate(domain, coordinates, camera, selected, out var original));
        Assert.Equal(new MapPoint(10, 30), original.Point);
        Assert.Same(selected, original.SelectedTarget);
        Assert.NotEqual(otherOccurrence, original.SelectedTarget);
        var destination = new MapFocus(domain, coordinates, new MapPoint(-8, 7), original.SelectedTarget);

        Assert.True(destination.TryApplyToCamera(domain, coordinates, camera, out var moved));

        Assert.Equal(new Vector3(-8, 20, 7), moved.Pivot);
        Assert.Equal(new Vector3(-5, 29, -6), moved.Pose.Position);
        Assert.Equal(camera.Pose.Position.Y, moved.Pose.Position.Y);
        Assert.Equal(camera.Pivot.Y, moved.Pivot.Y);
        Assert.Equal(camera.Distance, moved.Distance);
        Assert.Equal(camera.Pose.Forward, moved.Pose.Forward);
        Assert.Equal(camera.Pose.Right, moved.Pose.Right);
        Assert.Equal(camera.Pose.Up, moved.Pose.Up);
        Assert.Same(camera.Lens, moved.Lens);
        Assert.Same(camera.Limits, moved.Limits);
        Assert.Same(selected, destination.SelectedTarget);
        Assert.True(MapFocus.TryCreate(domain, coordinates, moved, destination.SelectedTarget, out var recaptured));
        Assert.Equal(destination.Point, recaptured.Point);
        Assert.Same(selected, recaptured.SelectedTarget);
        Assert.True(original.TryApplyToCamera(domain, coordinates, moved, out var restored));
        Assert.Equal(camera.Pivot, restored.Pivot);
        Assert.Equal(camera.Pose.Position, restored.Pose.Position);
        Assert.Equal(camera.Pose.Up, restored.Pose.Up);
        Assert.Same(camera.Lens, restored.Lens);
        Assert.Same(camera.Limits, restored.Limits);
        Assert.Equal(new Vector3(10, 20, 30), camera.Pivot);
        Assert.Equal(new Vector3(13, 29, 17), camera.Pose.Position);
    }

    /// <summary>Recreated bindings and newer generations cannot publish old focus or a foreign selected occurrence.</summary>
    [Fact]
    public void ExactDomainReferenceRejectsReboundFocusAndSelection()
    {
        var document = Document("DFF");
        var coordinates = Assert.IsType<MapCoordinateSpace>(
            NativeSceneMapAdapter.Create(ModelSourceKind.RenderWareDff, document, 0));
        var domain = Domain(document);
        InspectionDomain[] replacements =
        [
            new(domain.SourceIdentity, domain.SourceGeneration, domain.CatalogIdentity, domain.ProviderIdentity,
                domain.GranularityIdentity, domain.TargetCount),
            new(domain.SourceIdentity, domain.SourceGeneration + 1, domain.CatalogIdentity, domain.ProviderIdentity,
                domain.GranularityIdentity, domain.TargetCount),
            new(domain.SourceIdentity, domain.SourceGeneration, new object(), domain.ProviderIdentity,
                domain.GranularityIdentity, domain.TargetCount),
            new(new object(), domain.SourceGeneration, domain.CatalogIdentity, domain.ProviderIdentity,
                domain.GranularityIdentity, domain.TargetCount)
        ];
        var camera = Camera(true);
        var focus = new MapFocus(domain, coordinates, new MapPoint(19, -23), new InspectionTarget(domain, 1));

        foreach (var replacement in replacements)
        {
            Assert.False(focus.IsCompatibleWith(replacement, coordinates));
            Assert.False(focus.TryApplyToCamera(replacement, coordinates, camera, out var rejected));
            Assert.Same(camera, rejected);
            Assert.False(MapFocus.TryCreate(domain, coordinates, camera, new InspectionTarget(replacement, 1),
                out var staleSelection));
            Assert.Null(staleSelection);
        }
        var sameFrame = Assert.IsType<MapCoordinateSpace>(
            NativeSceneMapAdapter.Create(ModelSourceKind.RenderWareDff, document, 0));
        Assert.True(focus.IsCompatibleWith(domain, sameFrame));
    }

    /// <summary>Declared unit metadata and admitted bases preserve the numeric frame without imposing static-scene restrictions.</summary>
    /// <param name="kind">The currently admitted ordinary model recipe.</param>
    /// <param name="format">Its exact Shared family.</param>
    /// <param name="skinned">Whether the fixture retains a real one-joint skin binding.</param>
    /// <param name="normalized">Reader normalization provenance, which never changes the declared canonical axes.</param>
    /// <param name="provenance">The retained physical-unit evidence category.</param>
    [Theory]
    [InlineData(ModelSourceKind.RenderWareDff, "DFF", true, false, SceneValueProvenance.Authored)]
    [InlineData(ModelSourceKind.GbaModel, "GBA", false, true, SceneValueProvenance.ReverseEngineered)]
    public void MetadataDoesNotScaleGeometryOrImposeAStaticGate(ModelSourceKind kind, string format, bool skinned,
        bool normalized, SceneValueProvenance provenance)
    {
        var units = new SceneUnits(.025, provenance, "exact reader declaration");
        var basis = new SceneSourceBasis(Vector3.UnitY, Vector3.UnitZ, SceneHandedness.RightHanded,
            normalizedByReader: normalized, right: normalized ? Vector3.UnitX : null);
        var document = Document(format, units: units, basis: basis, skinned: skinned, animated: true);
        var geometry = document.Meshes[0].Primitives[0];
        var animation = Assert.Single(document.Animations);
        var material = Assert.Single(document.Materials);

        var coordinates = Assert.IsType<MapCoordinateSpace>(NativeSceneMapAdapter.Create(kind, document, 0));

        Assert.Equal(PreviewUnitId, coordinates.Units);
        Assert.True(coordinates.TryFromWorld(new Vector3(40, 90, -80), out var point));
        Assert.Equal(new MapPoint(40, -80), point);
        Assert.Same(units, document.Units);
        Assert.Same(basis, document.SourceBasis);
        Assert.Same(animation, document.Animations[0]);
        Assert.Same(material, document.Materials[0]);
        Assert.Equal(new Vector4(.2f, .4f, .6f, .8f), material.BaseColor);
        Assert.Same(geometry, document.Meshes[0].Primitives[0]);
        Assert.Equal(new Vector3(2, 3, 5), geometry.Vertices[0].Position);
        if (skinned)
        {
            Assert.Single(document.Skins);
            Assert.NotNull(geometry.SkinInfluences);
            Assert.Equal(0, document.Nodes[0].SkinIndex);
        }
    }

    /// <summary>Unknown recipes, mismatched families, absent identities and foreign basis declarations remain unmapped.</summary>
    /// <param name="kind">The original source recipe, including deliberate unsupported level paths.</param>
    /// <param name="format">The source-family declaration, compared exactly.</param>
    /// <param name="identity">The optional exact source-occurrence identity.</param>
    /// <param name="basisMode">The exact unknown or noncanonical basis declaration, independent of reader normalization.</param>
    [Theory]
    [InlineData(ModelSourceKind.Generic, "DDM", Identity, "none")]
    [InlineData(ModelSourceKind.GbaLevel, "GBA", Identity, "none")]
    [InlineData(ModelSourceKind.DdmPlacedLevel, "DDM", Identity, "none")]
    [InlineData(ModelSourceKind.Ddm, "ddm", Identity, "none")]
    [InlineData(ModelSourceKind.Ddm, "DFF", Identity, "none")]
    [InlineData(ModelSourceKind.Psx, "PSX", null, "none")]
    [InlineData(ModelSourceKind.Psx, "PSX", "", "none")]
    [InlineData(ModelSourceKind.Psx, "PSX", " \t", "none")]
    [InlineData(ModelSourceKind.Ddm, "DDM", Identity, "unknown")]
    [InlineData(ModelSourceKind.Ddm, "DDM", Identity, "z-up")]
    [InlineData(ModelSourceKind.Ddm, "DDM", Identity, "normalized-z-up")]
    [InlineData(ModelSourceKind.Ddm, "DDM", Identity, "wrong-forward")]
    [InlineData(ModelSourceKind.Ddm, "DDM", Identity, "wrong-right")]
    [InlineData(ModelSourceKind.Ddm, "DDM", Identity, "unknown-handedness")]
    [InlineData(ModelSourceKind.Ddm, "DDM", Identity, "left-handedness")]
    public void UnsupportedDeclarationsRemainUnmapped(ModelSourceKind kind, string format, string? identity,
        string basisMode)
    {
        var basis = basisMode switch
        {
            "unknown" => SceneSourceBasis.Unknown,
            "z-up" => new SceneSourceBasis(Vector3.UnitZ, -Vector3.UnitY, SceneHandedness.RightHanded),
            "normalized-z-up" => new SceneSourceBasis(Vector3.UnitZ, -Vector3.UnitY,
                SceneHandedness.RightHanded, normalizedByReader: true),
            "wrong-forward" => new SceneSourceBasis(Vector3.UnitY, -Vector3.UnitZ,
                SceneHandedness.RightHanded, normalizedByReader: true),
            "wrong-right" => new SceneSourceBasis(Vector3.UnitY, Vector3.UnitZ,
                SceneHandedness.RightHanded, normalizedByReader: true, right: -Vector3.UnitX),
            "unknown-handedness" => new SceneSourceBasis(Vector3.UnitY, Vector3.UnitZ,
                SceneHandedness.Unknown, normalizedByReader: true),
            "left-handedness" => new SceneSourceBasis(Vector3.UnitY, Vector3.UnitZ,
                SceneHandedness.LeftHanded, normalizedByReader: true),
            _ => null
        };
        var document = Document(format, identity, basis: basis);

        Assert.Null(NativeSceneMapAdapter.Create(kind, document, 0));
        Assert.Equal(identity, document.SourceIdentity);
        Assert.Same(basis, document.SourceBasis);
    }

    /// <summary>Invalid document and scene arguments fail explicitly instead of being confused with unsupported metadata.</summary>
    [Fact]
    public void InvalidArgumentsFailBeforeAFrameCanBePublished()
    {
        var document = Document("DDM");
        Assert.Throws<ArgumentNullException>(() => NativeSceneMapAdapter.Create(ModelSourceKind.Ddm, null!, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => NativeSceneMapAdapter.Create(ModelSourceKind.Ddm, document, -1));
        Assert.Throws<ArgumentOutOfRangeException>(() => NativeSceneMapAdapter.Create(ModelSourceKind.Ddm, document, 2));
        var empty = new SharedModelDocument("DDM", "same name", [], [], [], sourceIdentity: Identity);
        Assert.Throws<ArgumentOutOfRangeException>(() => NativeSceneMapAdapter.Create(ModelSourceKind.Ddm, empty, 0));
    }

    /// <summary>Creates tiny immutable geometry with repeated scene names, nonzero root translation and optional live domains.</summary>
    /// <param name="format">The exact declared Shared source family.</param>
    /// <param name="identity">The exact source-occurrence identity, including deliberately absent values.</param>
    /// <param name="units">Optional unit metadata retained independently from vertex coordinates.</param>
    /// <param name="basis">Optional source-basis metadata retained without conversion.</param>
    /// <param name="skinned">Whether to bind the mesh to its existing child joint.</param>
    /// <param name="animated">Whether to retain an ordinary two-key translation clip.</param>
    /// <returns>A source document whose existing values must survive coordinate-frame creation unchanged.</returns>
    private static SharedModelDocument Document(string format, string? identity = Identity, SceneUnits? units = null,
        SceneSourceBasis? basis = null, bool skinned = false, bool animated = false)
    {
        SceneSkinInfluences? influences = null;
        int? skinIndex = null;
        SceneSkin[] skins = [];
        if (skinned)
        {
            influences = new SceneSkinInfluences(1, [0, 0, 0], [1, 1, 1]);
            skinIndex = 0;
            skins = [new SceneSkin("same joint palette", [1], [Matrix4x4.Identity])];
        }
        SceneAnimation[] animations = [];
        if (animated)
        {
            var track = new SceneTransformTrack(1, SceneTransformProperty.Translation, [0, 1], [0, 0, 0, 3, 4, 5]);
            animations = [new SceneAnimation("same clip", [], transformTracks: [track])];
        }
        SceneVertex[] vertices =
        [
            new(new Vector3(2, 3, 5), Vector3.UnitY, Vector4.One, Vector2.Zero),
            new(new Vector3(-7, 11, 13), Vector3.UnitY, Vector4.One, Vector2.UnitX),
            new(new Vector3(17, -19, 23), Vector3.UnitY, Vector4.One, Vector2.UnitY)
        ];
        var primitive = new ScenePrimitive("source triangle", vertices, [0, 1, 2], materialIndex: 0,
            skinInfluences: influences);
        SceneNode[] nodes =
        [
            new("same node", Matrix4x4.CreateTranslation(31, 41, 59), [1], meshIndex: 0, skinIndex: skinIndex),
            new("same node", Matrix4x4.Identity)
        ];
        return new SharedModelDocument(format, "same name", [new SceneDefinition("same scene", [0]),
                new SceneDefinition("same scene", [0])], nodes, [new SceneMesh("same mesh", [primitive])],
            [new SceneMaterial("source material", new Vector4(.2f, .4f, .6f, .8f))], animations: animations,
            sourceIdentity: identity, skins: skins, units: units, sourceBasis: basis);
    }

    /// <summary>Retains the original document and a two-occurrence target mapping behind an explicit source generation.</summary>
    /// <param name="document">The original immutable model document.</param>
    /// <returns>The exact Shared binding used for both sides of focus transfer.</returns>
    private static InspectionDomain Domain(SharedModelDocument document) =>
        new(new object(), 7, document, new object(), new object(), 2);

    /// <summary>Creates a rolled camera with distinct eye and pivot heights and an explicit retained lens and limits.</summary>
    /// <param name="perspective">Whether to use perspective rather than a signed authored orthographic lens.</param>
    /// <returns>A finite camera whose translation is independently calculable in whole preview units.</returns>
    private static CameraNavigationState Camera(bool perspective)
    {
        var lens = CameraLens.Perspective(1.125f, .125f, 6000);
        if (!perspective)
        {
            lens = CameraLens.AuthoredOrthographic(-80, 25, 0, 4000);
        }
        return new CameraNavigationState(new Vector3(13, 29, 17), new Vector3(10, 20, 30), new Vector3(1, 1, .25f),
            lens, new CameraNavigationLimits(1, 1000, 1, 500));
    }
}
