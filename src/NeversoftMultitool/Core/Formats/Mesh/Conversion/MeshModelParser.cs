using System.Diagnostics;
using System.Numerics;
using NeversoftMultitool.Core.Formats.Animation;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Collision;
using NeversoftMultitool.Core.Formats.Gba;
using NeversoftMultitool.Core.Formats.Mesh.Ddm;
using NeversoftMultitool.Core.Formats.Mesh.Detection;
using NeversoftMultitool.Core.Formats.Mesh.N64;
using NeversoftMultitool.Core.Formats.Mesh.Nds;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Geom;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Scene;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Skeleton;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Skin;
using NeversoftMultitool.Core.Formats.Mesh.Psp;
using NeversoftMultitool.Core.Formats.Mesh.Psx;
using NeversoftMultitool.Core.Formats.Mesh.RenderWare;
using NeversoftMultitool.Core.Formats.Mesh.XbxScene;
using NeversoftMultitool.Core.Formats.Texture.Ps2Scene;
using NeversoftMultitool.Core.Formats.Trg;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

public sealed class MeshModelParser : IModelParser
{
    private static readonly string[] Ps2TexExtensions = [".tex.ps2", ".tex", ".img.ps2", ".stex", ".img"];
    private static readonly string[] Ps2TexSubdirs = ["TEX", "Textures", "IMG"];
    private static readonly string[] PcSkinExtensions = [".skin.wpc", ".skin.xbx"];
    private static readonly string[] PcSkinSubdirs = ["SKIN", "Models"];

    public ModelDocument Parse(MeshImportRequest request)
    {
        request.CancellationToken.ThrowIfCancellationRequested();
        var document = request.SourceKind switch
        {
            ModelSourceKind.Collision => ParseCollision(request),
            ModelSourceKind.Ddm => request.HasPlacedPsxCompanion
                ? ParsePlacedDdm(request)
                : ParseDdm(request),
            ModelSourceKind.Psx => ParsePsx(request),
            ModelSourceKind.Ps2Scene => ParsePs2Scene(request),
            ModelSourceKind.Ps2Geom => ParsePs2Geom(request),
            ModelSourceKind.Ps2Worldzone => ParsePs2Worldzone(request),
            ModelSourceKind.XbxScene => ParseXbxScene(request),
            ModelSourceKind.RenderWareDff => ParseRwDff(request),
            ModelSourceKind.RenderWareBsp => ParseRwBsp(request),
            ModelSourceKind.N64Model => ParseN64Model(request),
            ModelSourceKind.GbaLevel => ParseGbaLevel(request),
            ModelSourceKind.GbaModel => ParseGbaModel(request),
            ModelSourceKind.NdsModel => ParseNdsModel(request),
            ModelSourceKind.NdsLevel => ParseNdsLevel(request),
            ModelSourceKind.NdsCollision => ParseNdsCollision(request),
            _ => throw new NotSupportedException($"Unsupported mesh source kind: {request.SourceKind}")
        };
        request.CancellationToken.ThrowIfCancellationRequested();

        if (request.IncludeCollisionOverlay && request.SourceKind != ModelSourceKind.Collision)
        {
            request.CancellationToken.ThrowIfCancellationRequested();
            CollisionOverlayResolver.TryPopulate(
                document,
                request.Source,
                request.FileName,
                request.SourceKind,
                request.WorldzoneScale,
                request.CancellationToken);
            request.CancellationToken.ThrowIfCancellationRequested();
        }

        return document;
    }

    private static ModelDocument ParseCollision(MeshImportRequest request)
    {
        var data = request.Source.ReadBytes();
        if (NgcCollisionBindingResolver.IsCollisionName(request.FileName))
        {
            var collision = NgcColFile.Parse(data);
            if (!NgcCollisionBindingResolver.TryResolveForCollision(
                    request.Source,
                    request.FileName,
                    collision,
                    out var renderScene,
                    out var binding,
                    out var companionName)
                || renderScene == null || binding == null || companionName == null)
            {
                throw new InvalidDataException(
                    "GameCube collision has no exact, structurally compatible render-scene position pool");
            }

            var ngcDocument = ModelDocument.CreateNative(
                request.OutputStem,
                ModelSourceKind.Collision,
                new NgcCollisionNativeSource(
                    collision,
                    renderScene,
                    companionName,
                    binding.PoolKind.ToString()),
                binding.RenderableTriangleCount);
            var added = NgcCollisionGeometryWriter.Populate(ngcDocument, collision, binding);
            if (added <= 0)
            {
                throw new InvalidDataException("GameCube collision contains no renderable triangles");
            }

            ngcDocument.NativeMetadata.Add(new CollisionRenderMetadata(collision.Objects.Length));
            ngcDocument.NativeMetadata.Add(new NgcCollisionRenderMetadata(
                companionName,
                binding.PoolKind.ToString(),
                collision.Objects.Length,
                added));
            return ngcDocument;
        }

        var scene = ColFile.Parse(data);
        var document = ModelDocument.CreateNative(
            request.OutputStem,
            ModelSourceKind.Collision,
            new CollisionNativeSource(scene),
            scene.Objects.Sum(static obj => obj.Faces.Length));
        document.NativeMetadata.Add(new CollisionRenderMetadata(scene.Objects.Length));
        CollisionGeometryWriter.PopulateCollision(
            document,
            scene,
            cancellationToken: request.CancellationToken);
        return document;
    }

    /// <summary>Prepares ordinary DDM geometry using a scoped, bounded snapshot of its original DDX companion.</summary>
    /// <param name="request">The retained model source, original companion overrides and preparation lifetime.</param>
    /// <returns>A document owning its decoded textures and complete first-wins texture-name catalog, without a DDX storage owner.</returns>
    /// <exception cref="InvalidDataException">The DDM, DDX catalog or an original payload range is malformed.</exception>
    /// <exception cref="OperationCanceledException">The retained source lifetime is canceled.</exception>
    /// <remarks>The original DDX cursor closes before LIT lookup and material preparation. Used texture bytes
    /// are decoded within the snapshot scope; only bound original DDS payloads are retained for authored mip/stage use.</remarks>
    private static ModelDocument ParseDdm(MeshImportRequest request)
    {
        var ddm = DdmFile.Parse(request.Source.ReadBytes());
        return MeshCompanionResolver.WithDdxCompanion(request.Source, request.OutputStem, ddxTextures =>
        {
            var lights = MeshCompanionResolver.LoadLitCompanion(request.Source, request.OutputStem);
            var textureDirs = MeshTextureHelper.BuildTextureSearchPaths(request.DdmTexturePath, request.OutputStem);
            var document = ModelDocument.CreateNative(
                request.OutputStem,
                ModelSourceKind.Ddm,
                new DdmNativeSource(ddm, request.OutputStem, ddxTextures?.Keys.ToArray(), lights));

            foreach (var material in ddm.Objects.SelectMany(static obj => obj.Materials))
            {
                document.Materials.Add(new RenderMaterial { Name = material.Name });
            }
            var explicitPsx = MeshCompanionResolver.ResolveExplicitPath(request.PsxPath, request.OutputStem, [".psx"], []);
            var companion = explicitPsx != null
                ? new FileSystemAssetSource(explicitPsx).ReadBytes()
                : request.Source.TryReadCompanion(request.OutputStem + ".psx");
            var textureSource = explicitPsx != null ? new FileSystemAssetSource(explicitPsx) : request.Source;
            var textureStates = DdmTextureSourceCatalog.Read(companion, textureSource, request.CancellationToken);
            DdmGeometryWriter.PopulateDdm(document, ddm, ddxTextures, textureDirs, textureStates: textureStates);
            return document;
        }, request.DdxPath, request.CancellationToken);
    }

    /// <summary>Preserves authored DDM placement through observed loose or archive companion reads.</summary>
    /// <param name="request">The retained source and existing explicit companion override options.</param>
    /// <returns>The placed document with its original geometry, source metadata and optional object bank.</returns>
    /// <exception cref="InvalidDataException">The claimed primary PSX layout is absent or cannot describe placements.</exception>
    /// <remarks>
    ///     Parsing always uses asset-source bytes; physical paths are retained only as legacy source descriptors.
    ///     Explicit CLI PSX overrides keep their existing precedence and use a filesystem asset source. Virtual
    ///     descriptors are entry-qualified identities rather than promises that a filesystem path exists.
    /// </remarks>
    private static ModelDocument ParsePlacedDdm(MeshImportRequest request)
    {
        var levelDdm = DdmFile.Parse(request.Source.ReadBytes());
        request.CancellationToken.ThrowIfCancellationRequested();
        var levelPsxName = request.OutputStem + ".psx";
        var explicitPsx = MeshCompanionResolver.ResolveExplicitPath(request.PsxPath, request.OutputStem, [".psx"], []);
        var levelPsxBytes = explicitPsx != null
            ? new FileSystemAssetSource(explicitPsx).ReadBytes()
            : request.Source.TryReadCompanion(levelPsxName);
        var levelPsx = levelPsxBytes != null ? PsxLayoutFile.Parse(levelPsxBytes) : null;
        if (levelPsx == null)
        {
            throw new InvalidDataException("The placed DDM's PSX companion is absent or has no valid placement layout.");
        }
        request.CancellationToken.ThrowIfCancellationRequested();
        var objectDdmName = request.OutputStem + "_o.ddm";
        var objectDdmBytes = request.Source.TryReadCompanion(objectDdmName);
        var objectDdm = objectDdmBytes != null ? DdmFile.Parse(objectDdmBytes) : null;
        var objectPsxName = request.OutputStem + "_o.psx";
        var explicitObjectPsx = objectDdm != null
            ? MeshCompanionResolver.ResolveExplicitPath(request.PsxPath, request.OutputStem + "_o", [".psx"], [])
            : null;
        byte[]? objectPsxBytes = null;
        if (objectDdm != null)
        {
            objectPsxBytes = explicitObjectPsx != null
                ? new FileSystemAssetSource(explicitObjectPsx).ReadBytes()
                : request.Source.TryReadCompanion(objectPsxName);
        }
        var objectPsx = objectPsxBytes != null ? PsxLayoutFile.Parse(objectPsxBytes) : null;
        request.CancellationToken.ThrowIfCancellationRequested();
        var ddmPath = request.Source.FileSystemPath ?? request.Source.DisplayName;
        var companionPsx = explicitPsx ?? request.Source.TryResolveCompanionPath(levelPsxName)
            ?? PlacedDdmCompanionIdentity(request.Source, levelPsxName);
        var objectsDdm = objectDdm != null
            ? request.Source.TryResolveCompanionPath(objectDdmName) ?? PlacedDdmCompanionIdentity(request.Source, objectDdmName)
            : null;
        var objectsPsx = objectPsxBytes != null
            ? explicitObjectPsx ?? request.Source.TryResolveCompanionPath(objectPsxName)
                ?? PlacedDdmCompanionIdentity(request.Source, objectPsxName)
            : null;

        var source = new DdmPlacedLevelNativeSource(
            ddmPath,
            companionPsx,
            objectsDdm,
            objectsPsx,
            request.OutputStem,
            request.Source.FileSystemPath is { } physicalPath ? Path.GetDirectoryName(physicalPath) : null);
        var document = ModelDocument.CreateNative(request.OutputStem, ModelSourceKind.DdmPlacedLevel, source);
        return MeshCompanionResolver.WithDdxCompanion(request.Source, request.OutputStem, ddxTextures =>
        {
            var textureDirs = MeshTextureHelper.BuildTextureSearchPaths(request.DdmTexturePath, request.OutputStem);
            var trigger = PsxLevelObjectPlacementResolver.TryLoadTriggerCompanion(
                request.Source, request.OutputStem);
            var objectSky = DdmSkyClassifier.Classify(objectDdm, trigger);
            if (PsxSkyDomeClassifier.FindSkyColor(trigger) is { } skyColor)
            {
                document.NativeMetadata.Add(new PsxSkyBackdropMetadata(skyColor));
            }

            // A file override identifies the base bank only; the object's distinct same-directory bank
            // must be resolved by its own stem rather than reusing the base file for every ordinal.
            var objectDdxPath = File.Exists(request.DdxPath) ? Path.GetDirectoryName(request.DdxPath) : request.DdxPath;
            return objectDdm is null ? Populate(null) : MeshCompanionResolver.WithDdxCompanion(
                request.Source, request.OutputStem + "_o", Populate, objectDdxPath, request.CancellationToken);

            ModelDocument Populate(IReadOnlyDictionary<string, byte[]>? objectTextures)
            {
                DdmGeometryWriter.PopulateDdmPlacedLevel(
                    document,
                    levelDdm,
                    levelPsx,
                    objectDdm,
                    objectPsx,
                    ddxTextures,
                    textureDirs,
                    objectSky,
                    levelTextureStates: DdmTextureSourceCatalog.Read(levelPsxBytes,
                        explicitPsx != null ? new FileSystemAssetSource(explicitPsx) : request.Source, request.CancellationToken),
                    objectTextureStates: DdmTextureSourceCatalog.Read(objectPsxBytes,
                        explicitObjectPsx != null ? new FileSystemAssetSource(explicitObjectPsx) : request.Source, request.CancellationToken),
                    objectDdxTextures: objectTextures ?? new Dictionary<string, byte[]>(),
                    objectTrigger: trigger,
                    objectBankName: request.OutputStem + "_o");
                return document;
            }
        }, request.DdxPath, request.CancellationToken);
    }

    /// <summary>Scopes a virtual companion descriptor to the exact primary asset without creating a physical path.</summary>
    /// <param name="source">The original loose/archive occurrence whose companion lookup supplied the bytes.</param>
    /// <param name="name">The companion basename requested through the source.</param>
    /// <returns>A source-qualified display identity; it must never be reopened as a filesystem path.</returns>
    private static string PlacedDdmCompanionIdentity(AssetSource source, string name) =>
        $"{source.DisplayName}::companion:{name}";

    /// <summary>
    ///     A model bundle carved from an N64 ROM. The shell supplies the
    ///     skeleton and naming, the render bank supplies the geometry, and the
    ///     ROM's shared light rig is read from boot.bin so lit surfaces can be
    ///     shaded the way the console shades them.
    /// </summary>
    private static ModelDocument ParseN64Model(MeshImportRequest request)
    {
        var shellData = request.Source.ReadBytes();
        var shell = PsxN64ShellFile.Parse(shellData)
                    ?? throw new InvalidOperationException(
                        "Not a readable N64 model shell (empty bundle slot or unrecognised container)");

        var native = new N64ModelNativeSource(
            shellData,
            shell,
            N64ModelCompanions.TryReadRenderBank(request.Source),
            N64ModelCompanions.TryReadRenderBankId(request.Source),
            N64ModelCompanions.BuildTextureProvider(request.Source),
            N64ModelCompanions.TryReadLightRig(request.Source),
            // Bound here rather than in the writer so the GUI and the CLI share
            // one path — the writer has no asset source of its own. Deferred so
            // a static export never runs the scan.
            slots => N64TrickTableLocator.ForBundle(request.Source, slots));

        var document = ModelDocument.CreateNative(request.OutputStem, ModelSourceKind.N64Model, native);
        N64ModelWriter.Populate(
            document,
            native,
            request.N64AnimationIndices,
            request.IncludeAllN64Animations,
            request.N64AnimationOneShot);
        return document;
    }

    /// <summary>
    ///     A DS level's collision world: the surface it is skated on, split by the
    ///     file's own surface word, plus the gameplay volumes tagged into it. The
    ///     edge network parses but is not emitted — see <see cref="NdsCollisionWriter" />.
    /// </summary>
    private static ModelDocument ParseNdsCollision(MeshImportRequest request)
    {
        if (!NdsCollisionFile.TryParse(request.Source.ReadBytes(), out var collision))
        {
            throw new InvalidOperationException(
                "Not a readable DS collision world (its sections did not tile the file)");
        }

        var document = new ModelDocument
        {
            Name = request.OutputStem,
            SourceKind = ModelSourceKind.NdsCollision
        };
        NdsCollisionWriter.Populate(document, collision);
        return document;
    }

    /// <summary>
    ///     A whole DS level: every geometry piece of one model set merged, its
    ///     cross-piece decals lifted, and its gameplay entities placed.
    ///     The set is identified by the row's own source entry — any piece of the set
    ///     names it, because a piece's file name carries the set id. Compositing needs
    ///     the CONTAINER (the other pieces and the level's .prp are sibling entries),
    ///     so this route requires an archive-backed source; a loose file has no set to
    ///     belong to.
    /// </summary>
    private static ModelDocument ParseNdsLevel(MeshImportRequest request)
    {
        if (request.Source is not ArchiveAssetSource archive)
        {
            throw new InvalidOperationException(
                "A DS level is composited from its container — open the cart (.nds) or its .gob");
        }

        if (!NdsModelCompanions.TryReadSetIds(request.Source, out var idA, out _))
        {
            throw new InvalidOperationException("The entry does not name a DS model set");
        }

        var container = archive.Backend.FileSystem;
        var textures = NdsTextureLookup.Build(container, request.CancellationToken);
        request.CancellationToken.ThrowIfCancellationRequested();
        var naming = NdsModelNaming.For(container);
        request.CancellationToken.ThrowIfCancellationRequested();
        var composed = NdsLevelComposer.Compose(
            container,
            idA,
            request.OutputStem,
            textures,
            naming,
            true,
            request.CancellationToken);

        return composed?.Document
               ?? throw new InvalidOperationException(
                   "The model set holds fewer than two pieces with geometry");
    }

    /// <summary>
    ///     One Vicarious Visions DS model: a packed Nintendo GX display list, run
    ///     through the hardware's own pipeline and textured from the bank its model
    ///     set names. Both halves come from the container the entry lives in, so this
    ///     works for a GUI row and the generic <c>mesh</c> command alike; see
    ///     <see cref="Nds.NdsModelCompanions" /> for what a per-entry caller can and
    ///     cannot reach.
    /// </summary>
    private static ModelDocument ParseNdsModel(MeshImportRequest request)
    {
        var data = request.Source.ReadBytes();
        if (!NdsGeometryFile.TryParseValidated(data, out var geometry))
        {
            throw new InvalidOperationException(
                "Not a readable DS geometry file (the display list did not consume its declared span)");
        }

        var groups = NdsGxInterpreter.Run(data, geometry);
        var textures = NdsModelCompanions.TryReadSetIds(request.Source, out var idA, out _)
            ? NdsModelCompanions.TryResolveTextures(request.Source, idA)
            : null;

        var document = new ModelDocument
        {
            Name = request.OutputStem,
            SourceKind = ModelSourceKind.NdsModel
        };

        // Fail-closed, as the command does: an inapplicable or undecodable selection
        // leaves the static document exactly as it would have been.
        var selected = SelectNdsClips(request);
        if (selected.Count > 0
            && NdsAnimatedModelWriter.TryPopulate(document, data, geometry, selected, textures) > 0)
        {
            return document;
        }

        NdsGeometryWriter.PopulateNdsGeometry(document, geometry, groups, textures);
        return document;
    }

    private static List<(string Name, NdsAnimationFile Clip)> SelectNdsClips(
        MeshImportRequest request)
    {
        var wanted = request.NdsAnimationIndices;
        if (!request.IncludeAllNdsAnimations && (wanted == null || wanted.Count == 0))
        {
            return [];
        }

        var picked = new List<(string, NdsAnimationFile)>();
        foreach (var (index, clip) in NdsModelCompanions.ReadClips(request.Source))
        {
            if (request.IncludeAllNdsAnimations || wanted!.Contains(index))
            {
                picked.Add(($"anim_{index}", clip));
            }
        }

        return picked;
    }

    /// <summary>
    ///     A carved GBA level: its generation's native record plus its <c>rom.gbarom</c>
    ///     companion (the record's pointers, art pools, and the ROM-executed collision
    ///     height functions all dereference into the ROM). The record's ROM offset is
    ///     recovered by matching its bytes against structurally discovered level-table
    ///     entries.
    /// </summary>
    private static ModelDocument ParseGbaLevel(MeshImportRequest request)
    {
        var record = request.Source.ReadBytes();
        var rom = request.Source.TryReadCompanion(GbaLevelCarver.RomEntryName)
                  ?? throw new InvalidOperationException(
                      $"Missing '{GbaLevelCarver.RomEntryName}' companion — carved GBA levels " +
                      "must stay beside the ROM they were carved from");
        var trueRecord = GbaLevelCarver.FindRecordOffset(rom, record);
        if (trueRecord < 0)
        {
            throw new InvalidOperationException("The level record does not belong to the companion ROM");
        }

        var levelName = request.OutputStem;
        var location = "";
        foreach (var carved in GbaLevelCarver.ListLevels(rom))
        {
            if (!carved.EntryName.EndsWith(Path.GetFileName(request.FileName), StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            levelName = carved.Name;
            location = carved.Location;
            break;
        }

        var native = new GbaLevelNativeSource(record, rom, trueRecord, levelName, location);
        var document = ModelDocument.CreateNative(request.OutputStem, ModelSourceKind.GbaLevel, native);
        GbaLevelGeometryWriter.Populate(document, native, request.VisibilityOverrides);
        return document;
    }

    /// <summary>
    ///     A carved GBA character: the roster record plus the ROM companion. The
    ///     character index is recovered by content — the record occurs exactly once,
    ///     at the character table.
    /// </summary>
    private static ModelDocument ParseGbaModel(MeshImportRequest request)
    {
        var record = request.Source.ReadBytes();
        var rom = request.Source.TryReadCompanion(GbaLevelCarver.RomEntryName)
                  ?? throw new InvalidOperationException(
                      $"Missing '{GbaLevelCarver.RomEntryName}' companion — carved GBA characters " +
                      "must stay beside the ROM they were carved from");
        // Three carts carve a .chr.gba, told apart by record length: THPS2's 0x4C
        // roster record, THPS3's 0x14 rider-directory record, and THPS4's 8-byte
        // model-directory record.
        if (record.Length == GbaThps3RiderModel.DirectoryRecordSize)
        {
            return ParseGbaThps3Rider(request, record, rom);
        }

        if (record.Length == GbaThps4RiderModel.DirectoryRecordSize)
        {
            return ParseGbaThps4Model(request, record, rom);
        }

        if (record.Length == GbaS3DModel.HeaderSize)
        {
            return ParseGbaS3DModel(request, record, rom);
        }

        var model = GbaSkaterModel.TryLocate(rom)
                    ?? throw new InvalidOperationException("The companion ROM does not carry the skater model");

        var at = rom.AsSpan().IndexOf(record);
        if (at < model.CharacterTableOffset || (at - model.CharacterTableOffset) % 0x4C != 0
                                            || (at - model.CharacterTableOffset) / 0x4C >= model.CharacterCount)
        {
            throw new InvalidOperationException("The character record does not belong to the companion ROM");
        }

        var characterIndex = (at - model.CharacterTableOffset) / 0x4C;
        var name = GbaSkaterModel.TryGetCharacterName(rom, model, characterIndex) ?? request.OutputStem;

        var native = new GbaModelNativeSource(record, rom, characterIndex, name, 0);
        var document = ModelDocument.CreateNative(request.OutputStem, ModelSourceKind.GbaModel, native);

        // Fail-closed: an animated request that names no exportable clip falls
        // back to the plain static export, byte-identical to a request with no
        // animation fields at all. Morph weights address every target of the
        // mesh, so one document carries ONE clip — callers wanting several
        // export several files.
        var clip = request.GbaAnimationIndices is { Count: > 0 } selection ? selection[0] : -1;
        if (clip < 0 || !GbaAnimatedModelWriter.TryPopulate(document, native, clip))
        {
            GbaModelGeometryWriter.Populate(document, native);
        }

        return document;
    }

    /// <summary>
    ///     A carved THPS3 rider: the directory record plus the ROM companion. The
    ///     record must BE the ROM's own rider directory entry, located by content.
    /// </summary>
    private static ModelDocument ParseGbaThps3Rider(MeshImportRequest request, byte[] record, byte[] rom)
    {
        var model = GbaThps3RiderModel.TryLocate(rom)
                    ?? throw new InvalidOperationException("The companion ROM does not carry the THPS3 rider");
        if (!rom.AsSpan(model.DirectoryOffset, GbaThps3RiderModel.DirectoryRecordSize).SequenceEqual(record))
        {
            throw new InvalidOperationException("The rider record does not belong to the companion ROM");
        }

        var native = new GbaThps3RiderNativeSource(record, rom);
        var document = ModelDocument.CreateNative(request.OutputStem, ModelSourceKind.GbaModel, native);

        // Same fail-closed contract as the THPS2 skater: one clip per document,
        // and a request naming no exportable clip is the plain static export.
        var clip = request.GbaAnimationIndices is { Count: > 0 } selection ? selection[0] : -1;
        if (clip < 0 || !GbaThps3RiderAnimatedWriter.TryPopulate(document, native, clip))
        {
            GbaThps3RiderGeometryWriter.Populate(document, native);
        }

        return document;
    }

    /// <summary>
    ///     A carved THPS4 model: its 8-byte directory record plus the ROM
    ///     companion. The writer resolves which of the six models the record names
    ///     by matching it against the ROM's own directory.
    /// </summary>
    private static ModelDocument ParseGbaThps4Model(MeshImportRequest request, byte[] record, byte[] rom)
    {
        var native = new GbaThps4RiderNativeSource(record, rom);
        var document = ModelDocument.CreateNative(request.OutputStem, ModelSourceKind.GbaModel, native);

        var clip = request.GbaAnimationIndices is { Count: > 0 } selection ? selection[0] : -1;
        if (clip < 0 || !GbaThps4RiderAnimatedWriter.TryPopulate(document, native, clip))
        {
            GbaThps4RiderGeometryWriter.Populate(document, native);
        }

        return document;
    }

    /// <summary>
    ///     A carved THUG / THUG2 / Sk8land model: its S3D header plus the ROM
    ///     companion. This generation has no directory, so the header is the
    ///     record and the writer re-locates the model by matching it.
    /// </summary>
    private static ModelDocument ParseGbaS3DModel(MeshImportRequest request, byte[] record, byte[] rom)
    {
        var native = new GbaS3DNativeSource(record, rom);
        var document = ModelDocument.CreateNative(request.OutputStem, ModelSourceKind.GbaModel, native);

        var clip = request.GbaAnimationIndices is { Count: > 0 } selection ? selection[0] : -1;
        if (clip < 0 || !GbaS3DAnimatedWriter.TryPopulate(document, native, clip))
        {
            GbaS3DGeometryWriter.Populate(document, native);
        }

        return document;
    }

    private static ModelDocument ParsePsx(MeshImportRequest request)
    {
        if (request is { NgageStartupSelection: not null, IncludeLevelObjects: false })
        {
            throw new ArgumentException("Explicit N-Gage startup selection requires level-object composition");
        }

        var psxData = request.Source.ReadBytes();
        // Banks bake pulses like every region (the engine ticks the obj
        // region every frame — see PsxSurfaceAnimationReader).
        var psxFile = PsxMeshFile.Parse(psxData)
                      ?? throw new InvalidOperationException("No mesh data");

        var textureProvider = MeshCompanionResolver.BuildPsxTextureProvider(request.Source, request.FileName, psxData);
        PshFile? pshFile = null;
        if (psxFile.HasHierarchy)
        {
            var stem = Path.GetFileNameWithoutExtension(request.FileName);
            var pshBytes = request.Source.TryReadCompanion(stem + ".psh");
            pshFile = pshBytes != null ? PshFile.Parse(pshBytes) : null;
        }

        var document = ModelDocument.CreateNative(
            request.OutputStem,
            ModelSourceKind.Psx,
            new PsxNativeSource(psxFile, textureProvider, pshFile));

        // v1 DirectMatrix clips render flat-absolute per part with NO
        // hierarchy composition (decomp RenderSuperItem 0x800968D8):
        // worldVert = R_rec·v_local + T_rec, both read straight from the
        // record. A HIER character (mullen, CARNAGE) whose driving anim is v1
        // must therefore bind its mesh to a FLAT skeleton — a parented one
        // re-composes each part through its ancestors and tears the stitch
        // seams (measured: mullen frame-1 seam 27→0.4, CARNAGE 26→2 once flat).
        // Flat supers (bruce/hawk) are already flat via all-root object tables,
        // so this only changes HIER+v1 characters; v2-compressed clips keep the
        // parented skeleton (they chain translations through the hierarchy).
        var forceFlatSkeleton = request.PsxFlatSkeleton || DrivingAnimationsAreV1Absolute(request);
        var visibility = PsxVisibilityResolver.Resolve(
            request.Source,
            request.FileName,
            psxFile,
            request.VisibilityOverrides);
        document.VisibilityGroups.AddRange(visibility.Groups);
        // Resolve this once from the model's complete embedded animation bank.
        // The one-chain signature needs all authored slots, not merely whichever
        // preview clip the user happened to select; the result is then shared by
        // geometry suppression, reconstruction, and generated frame rotations.
        var splineChains = PsxSplineAppendageGeometry.DiscoverControllerChains(
            psxFile, request.Source, psxData);
        var reconstructSplineAppendages = request.PsxAnimationOptions != null
                                          && (request.PsxAnimationClips is { Count: > 0 }
                                              || request.PsxDecodedAnimations is { Count: > 0 });
        PsxSplineClawLocator.ResolvedClaw? splineClaw = null;
        if (reconstructSplineAppendages && splineChains.Count == 4)
        {
            try
            {
                // Discover the unique sibling tip kit by content. Dedicated
                // payloads rank ahead of mapped or conservative legacy bank
                // candidates; an ambiguous scope deliberately has no tip.
                splineClaw = PsxSplineClawLocator.Locate(request.Source);
            }
            catch (Exception ex)
            {
                // The controller tubes remain useful when an archive lacks or
                // truncates the optional runtime claw model.
                Debug.WriteLine(
                    $"Unable to resolve optional PSX spline claw companion: {ex.Message}");
            }
        }

        var geometryContext = new PsxGeometryWriter.PsxGeometryWriterContext
        {
            EngineLight = PsxEngineLight.FromName(request.PsxLightPreset)
        };
        PsxGeometryWriter.PopulatePsx(
            document, psxFile, textureProvider, pshFile,
            forceFlatSkeleton, request.PsxFlatBoneIndices, splineClaw,
            splineChains, visibility.HiddenObjectIndices,
            reconstructSplineAppendages, context: geometryContext);

        if (request.IncludeLevelObjects
            && !PsxGeometryHelpers.UsesCombinedPsxCharacterAssembly(psxFile))
        {
            PopulatePsxLevelObjectCompanion(
                document, request, geometryContext, psxFile,
                visibility.HiddenObjectIndices);
        }

        if (request.PsxAnimationOptions is { } animationOptions
            && document.Skeletons.Count > 0)
        {
            var clips = request.PsxAnimationClips;
            if (clips is { Count: > 0 })
            {
                PsxAnimationChannelWriter.PopulatePsxAnimationClips(
                    document, psxFile, 0, clips, animationOptions);
                if (reconstructSplineAppendages)
                {
                    PsxSplineAppendageGeometry.ApplyGeneratedFrameRotations(
                        document, 0, splineChains, clips);
                }
            }
            else if (request.PsxDecodedAnimations is { Count: > 0 } animations)
            {
                PsxAnimationChannelWriter.PopulatePsxAnimations(
                    document, psxFile, 0, animations, animationOptions);
                if (reconstructSplineAppendages)
                {
                    var clipsForFrames = animations
                        .Select(static entry => new PsxAnimationClip(entry.Name, entry.Animation))
                        .ToArray();
                    PsxSplineAppendageGeometry.ApplyGeneratedFrameRotations(
                        document, 0, splineChains, clipsForFrames);
                }
            }
        }

        return document;
    }

    /// <summary>
    ///     Spider-Man levels attach <c>*_g.psx</c> as environment geometry and
    ///     add two placement layers, both drawn from the sibling
    ///     <c>items.psx</c>/<c>*_o.psx</c> banks:
    ///     <list type="bullet">
    ///         <item>
    ///             the <c>*_o.psx</c> model bank, whose object table is itself a
    ///             placed layer (stored positions are authored world instances — the
    ///             DDM layout convention), with sibling TRG PLATFORM/MANIPOB nodes
    ///             overlaying scripted re-instances; bank meshes shared with
    ///             items.psx render from the items copy;
    ///         </item>
    ///         <item>
    ///             TRG POWERUP nodes, rendered as items.psx pickups keyed by
    ///             <c>pickupType</c> (<see cref="PsxPowerupPlacementResolver" />).
    ///         </item>
    ///     </list>
    ///     Both merge into ONE items geometry pass. The POWERUP layer works even
    ///     when no <c>*_o.psx</c> companion exists.
    /// </summary>
    private static void PopulatePsxLevelObjectCompanion(
        ModelDocument document,
        MeshImportRequest request,
        PsxGeometryWriter.PsxGeometryWriterContext geometryContext,
        PsxMeshFile levelMesh,
        IReadOnlySet<int>? hiddenLevelObjectIndices)
    {
        var geometryTranslationDivisor = levelMesh.TranslationDivisor;
        MeshCompanionResolver.PsxLevelCompanions companions;
        NgageStartupScene.Resolution? startupResolution = null;
        if (request.NgageStartupSelection is { } startup)
        {
            startupResolution =
                NgageStartupScene.Resolve(request.Source, request.FileName, startup, request.CancellationToken);
            companions = startupResolution.Companions;
        }
        else if (!MeshCompanionResolver.TryResolvePsxLevelCompanions(
                     request.Source, request.FileName, out companions))
        {
            return;
        }

        try
        {
            // Parse the level's TRG and items.psx once; both layers consume them.
            var trg = PsxLevelObjectPlacementResolver.TryLoadTriggerCompanion(
                request.Source, companions.LevelStem);
            var items = PsxItemsBankSubstitution.TryLoadItems(request.Source);

            // The engine clears the framebuffer to the TRG's SetSkyColor every
            // frame (Db_UpdateSky) whether or not a sky dome exists, so record
            // the backdrop at document scope independent of the bank/dome path
            // below — a domeless region (skny_2's SkNY_O2 bank carries no
            // background object) still has its authored night-blue clear.
            if (PsxSkyDomeClassifier.FindSkyColor(trg) is { } backdropColor)
            {
                document.NativeMetadata.Add(new PsxSkyBackdropMetadata(backdropColor));
            }

            // Terrain query over the level's own render geometry (the surface the
            // engine ray-casts) so grounded POWERUP pickups reseat onto the floor.
            var terrain = PsxTerrainHeightField.BuildFromLevel(levelMesh);
            var pickupTerrain = terrain.IsEmpty ? null : terrain;

            // items-object placements accumulated from the POWERUP layer and the
            // bank substitution, emitted as a single items geometry pass.
            var itemsPlacements = new Dictionary<int, List<PsxLevelObjectPlacement>>();

            // POWERUP layer first: it is authoritative for pickups, so the bank
            // layer drops any bank object whose mesh a POWERUP node already places.
            var suppressHashes = PsxPowerupPlacementResolver.EmptyHashSet;
            if (items != null
                && PsxPowerupPlacementResolver.Resolve(trg, items.File, geometryTranslationDivisor, pickupTerrain)
                    is { } powerupPlacements)
            {
                MergeItemsPlacements(itemsPlacements, powerupPlacements);
                suppressHashes = PsxPowerupPlacementResolver.PlacedModelHashes(
                    items.File, powerupPlacements);
            }

            var skyPrimitiveCountBeforeBank = CountPsxSkyPrimitives(document);
            PopulatePsxBankLayer(
                document, request, geometryContext, companions,
                trg, items, itemsPlacements, suppressHashes, levelMesh,
                hiddenLevelObjectIndices, startupResolution?.SpooledRegions);

            // Spider-Man v2.1 occasionally selects another environment's bank
            // in AUTOEXEC (L1A2a -> L1A2_O, LFA variants -> LFA1_O, DEM4 ->
            // L5A5_O). Ten Windows regions already carry a same-stem copy of
            // their registered sky, so the authored bank is a FALLBACK only
            // when the ordinary bank scope emitted no sky. Compare the local
            // before/after primitive count rather than any preexisting sky tag
            // the main document might acquire from another composition layer.
            if (CountPsxSkyPrimitives(document) == skyPrimitiveCountBeforeBank)
            {
                PopulatePsxAlternateAuthoredSkyIfAvailable(
                    document,
                    request,
                    geometryContext,
                    companions,
                    levelMesh);
            }

            if (items != null && itemsPlacements.Count > 0)
            {
                PsxGeometryWriter.PopulatePsx(
                    document,
                    items.File,
                    items.TextureProvider,
                    nodeNamePrefix: "items",
                    context: geometryContext,
                    objectPlacements: itemsPlacements.ToDictionary(
                        static pair => pair.Key,
                        static pair => (IReadOnlyList<PsxLevelObjectPlacement>)pair.Value));
            }

            PopulatePsxPlacedTraffic(
                document,
                request,
                geometryContext,
                companions.LevelStem,
                trg,
                geometryTranslationDivisor);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            // Both layers are optional. A malformed or unrelated sibling must
            // not prevent the selected geometry layer from opening.
            Debug.WriteLine(
                $"Unable to parse optional PSX level-object companion: {ex.Message}");
        }
    }

    private static int CountPsxSkyPrimitives(ModelDocument document)
    {
        return document.Meshes
            .SelectMany(static mesh => mesh.Primitives)
            .Count(static primitive =>
                primitive.NativeMetadata.OfType<PsxSkyRenderMetadata>().Any());
    }

    /// <summary>
    ///     Adds only TRG-registered background objects from a uniquely owned,
    ///     different AUTOEXEC-selected Spider-Man bank. The layer is atomic:
    ///     malformed bank/texture/writer data restores both the document and
    ///     the shared PSX writer caches before the ordinary bank/items layers
    ///     continue.
    /// </summary>
    private static void PopulatePsxAlternateAuthoredSkyIfAvailable(
        ModelDocument document,
        MeshImportRequest request,
        PsxGeometryWriter.PsxGeometryWriterContext geometryContext,
        MeshCompanionResolver.PsxLevelCompanions companions,
        PsxMeshFile levelMesh)
    {
        request.CancellationToken.ThrowIfCancellationRequested();
        if (!MeshCompanionResolver.TryResolvePsxAlternateAuthoredSkyBank(
                request.Source,
                request.FileName,
                companions.BankCompanionName,
                out var resolution,
                request.CancellationToken))
        {
            return;
        }

        var documentSnapshot = ModelDocumentAppendSnapshot.Capture(document);
        var contextSnapshot = geometryContext.CaptureRollbackPoint();
        try
        {
            request.CancellationToken.ThrowIfCancellationRequested();
            var bank = PsxMeshFile.Parse(resolution.BankBytes);
            if (bank == null || PsxGeometryHelpers.UsesCombinedPsxCharacterAssembly(bank))
            {
                return;
            }

            request.CancellationToken.ThrowIfCancellationRequested();
            var sky = PsxSkyDomeClassifier.ClassifyExplicitRegistrationsOnly(
                bank,
                resolution.Trigger);
            if (sky == null || sky.ObjectIndices.Count == 0)
            {
                return;
            }

            var anchor = sky.AnchorNodePosition != null
                ? PsxLevelObjectPlacementResolver.CreateNodeTranslation(
                    sky.AnchorNodePosition, levelMesh.TranslationDivisor)
                : Matrix4x4.CreateTranslation(PsxSkyDomeClassifier.LevelCentroidGltf(levelMesh));
            var placements = sky.ObjectIndices.ToDictionary(
                static objectIndex => objectIndex,
                _ => (IReadOnlyList<PsxLevelObjectPlacement>)
                [
                    new PsxLevelObjectPlacement(
                        PsxLevelObjectPlacementResolver.BankInstanceNodeIndex,
                        anchor)
                ]);

            var meshStart = document.Meshes.Count;
            var nodeStart = document.Nodes.Count;
            PsxGeometryWriter.PopulatePsx(
                document,
                bank,
                MeshCompanionResolver.BuildPsxTextureProvider(
                    request.Source,
                    resolution.BankCompanionName,
                    resolution.BankBytes),
                nodeNamePrefix: "objects",
                context: geometryContext,
                objectPlacements: placements,
                skyObjectIndices: sky.ObjectIndices,
                skyLayerOrder: sky.LayerOrder,
                skyColor: sky.SkyColor);
            request.CancellationToken.ThrowIfCancellationRequested();

            var emittedMeshes = document.Meshes.Skip(meshStart).ToArray();
            var emittedNodes = document.Nodes.Skip(nodeStart).ToArray();
            if (emittedMeshes.Length == 0
                || emittedNodes.Length == 0
                || emittedMeshes.Sum(static mesh =>
                    mesh.Primitives.Sum(static primitive => primitive.TriangleCount)) <= 0
                || emittedMeshes.Any(static mesh =>
                    !mesh.Name.StartsWith("sky__", StringComparison.Ordinal)
                    || mesh.Primitives.Count == 0
                    || mesh.Primitives.Any(static primitive =>
                        primitive.NativeMetadata.OfType<PsxSkyRenderMetadata>().Count() != 1))
                || emittedNodes.Any(static node =>
                    !node.Name.StartsWith("sky__", StringComparison.Ordinal)))
            {
                throw new InvalidDataException(
                    "Alternate PSX sky bank emitted incomplete or non-sky geometry");
            }
        }
        catch (OperationCanceledException)
        {
            documentSnapshot.Restore(document);
            geometryContext.Restore(contextSnapshot);
            throw;
        }
        catch (Exception ex)
        {
            documentSnapshot.Restore(document);
            geometryContext.Restore(contextSnapshot);
            Debug.WriteLine(
                $"Unable to compose optional alternate PSX sky bank: {ex.Message}");
        }
    }

    /// <summary>
    ///     Emits independently-spooled traffic supers at their proven initial
    ///     TRG positions. Runtime-created traffic is intentionally absent from
    ///     the authored initial scene; those placements are exposed as a
    ///     default-disabled snapshot because their road motion, repeats, and
    ///     script timing are not reconstructed here.
    /// </summary>
    private static void PopulatePsxPlacedTraffic(
        ModelDocument document,
        MeshImportRequest request,
        PsxGeometryWriter.PsxGeometryWriterContext geometryContext,
        string levelStem,
        TrgFile? trg,
        float levelTranslationDivisor)
    {
        try
        {
            var resolved = PsxPlacedTrafficResolver.Resolve(
                request.Source, trg, levelTranslationDivisor);
            if (resolved.Count == 0)
            {
                return;
            }

            var assetHash = QbKey.QbKey.Hash(levelStem.ToUpperInvariant());
            var scripted = resolved
                .Where(static placement => !placement.InitiallyCreated)
                .ToArray();
            var scriptedEnabled = false;
            if (scripted.Length > 0)
            {
                var id = $"psx.scripted_traffic.{assetHash:X8}";
                scriptedEnabled = request.VisibilityOverrides?
                    .TryGetValue(id, out var selected) == true && selected;
                document.VisibilityGroups.Add(new ModelVisibilityGroup
                {
                    Id = id,
                    Label = "Possible scripted traffic snapshot",
                    DefaultEnabled = false,
                    IsEnabled = scriptedEnabled,
                    Source = ModelVisibilityGroupSource.TriggerCondition,
                    SourceReference =
                        "Script-reachable BADDY nodes "
                        + string.Join(", ", scripted
                            .Select(static placement => placement.TriggerNodeIndex)
                            .Distinct()
                            .Order())
                        + "; initial road positions only (no path motion, timing, or repeats)"
                });
            }

            var selectedPlacements = resolved
                .Where(placement => placement.InitiallyCreated || scriptedEnabled)
                .ToArray();
            if (selectedPlacements.Length == 0)
            {
                return;
            }

            var emittedTraffic = false;
            foreach (var sourceGroup in selectedPlacements.GroupBy(static placement => placement.Source))
            {
                emittedTraffic |= TryPopulatePsxPlacedTrafficSource(
                    document,
                    request.Source,
                    geometryContext.EngineLight,
                    sourceGroup.Key,
                    sourceGroup.ToArray());
            }

            if (emittedTraffic)
            {
                ModelDocumentGeometryAdapter.FinalizeTriangleCount(document);
            }
        }
        catch (Exception ex)
        {
            // Traffic is an optional runtime layer. Its TRG evidence, model,
            // texture, or animation must never prevent the selected level and
            // its ordinary object companions from opening.
            Debug.WriteLine(
                $"Unable to parse optional PSX placed traffic: {ex.Message}");
        }
    }

    internal static bool TryPopulatePsxPlacedTrafficSource(
        ModelDocument document,
        AssetSource levelSource,
        PsxEngineLight? engineLight,
        PsxPlacedTrafficSource source,
        IReadOnlyList<PsxPlacedTrafficPlacement> placements)
    {
        var snapshot = ModelDocumentAppendSnapshot.Capture(document);
        try
        {
            if (placements.Count == 0)
            {
                return false;
            }

            MeshChecksumTextureResolver? textureProvider = null;
            try
            {
                textureProvider = MeshCompanionResolver.BuildPsxTextureProvider(
                    levelSource, source.CompanionName, source.Bytes);
            }
            catch (Exception ex)
            {
                // Missing or malformed optional texture libraries should leave
                // usable untextured traffic geometry, not suppress the source.
                Debug.WriteLine(
                    $"Unable to resolve PSX traffic textures for "
                    + $"{source.CompanionName}: {ex.Message}");
            }

            var pshFile = TryLoadPsxTrafficHierarchy(levelSource, source);
            var sourceStem = Path.GetFileNameWithoutExtension(source.CompanionName);
            var modelAnimation = new ModelAnimation
            {
                Name = $"{sourceStem}_anim_0"
            };
            var clip = new PsxAnimationClip("anim_0", source.Animation);
            var animationOptions = new PsxAnimationOptions();

            for (var placementIndex = 0; placementIndex < placements.Count; placementIndex++)
            {
                var placement = placements[placementIndex];
                if (!IsFinite(placement.RootTransform))
                {
                    throw new InvalidDataException(
                        $"Traffic BADDY {placement.TriggerNodeIndex} has a non-finite root transform.");
                }

                var instanceName =
                    $"traffic_{sourceStem}_{placement.TriggerNodeIndex:D4}_{placementIndex:D3}";
                var skeletonIndex = document.Skeletons.Count;
                var meshStart = document.Meshes.Count;
                var nodeStart = document.Nodes.Count;
                PsxSkinnedGeometryWriter.PopulatePsxSkinned(
                    document,
                    source.MeshFile,
                    pshFile,
                    textureProvider,
                    // A v1 direct-matrix clip carries absolute per-part world
                    // transforms even when its model ships a HIER table. As in
                    // the primary character path, its bind must be flat or the
                    // glTF hierarchy re-composes and tears those parts apart.
                    !source.MeshFile.HasHierarchy
                    || source.Animation.AbsoluteWorldTranslations,
                    null,
                    null,
                    null,
                    null,
                    false,
                    engineLight,
                    $"{instanceName}_skeleton",
                    placement.RootTransform,
                    $"{instanceName}_",
                    $"{instanceName}_mesh");

                if (!IsValidTrafficInstance(
                        document, skeletonIndex, meshStart, nodeStart))
                {
                    throw new InvalidDataException(
                        $"Traffic BADDY {placement.TriggerNodeIndex} emitted no complete skinned geometry.");
                }

                if (!PsxAnimationChannelWriter.AppendPsxAnimationClipChannels(
                        modelAnimation,
                        document,
                        source.MeshFile,
                        skeletonIndex,
                        clip,
                        animationOptions))
                {
                    throw new InvalidDataException(
                        $"Traffic BADDY {placement.TriggerNodeIndex} emitted no animation channels.");
                }
            }

            document.Animations.Add(modelAnimation);
            return true;
        }
        catch (Exception ex)
        {
            snapshot.Restore(document);
            // Sources are independent (taxi, van, cable car, ...). Keep the
            // other traffic types usable when one optional payload is novel or
            // malformed.
            Debug.WriteLine(
                $"Unable to emit PSX traffic source {source.CompanionName}: {ex.Message}");
            return false;
        }
    }

    private static bool IsValidTrafficInstance(
        ModelDocument document,
        int skeletonIndex,
        int meshStart,
        int nodeStart)
    {
        if (document.Skeletons.Count != skeletonIndex + 1
            || document.Meshes.Count <= meshStart
            || document.Nodes.Count <= nodeStart)
        {
            return false;
        }

        var referencedMeshes = document.Nodes
            .Skip(nodeStart)
            .Where(static node => node.MeshIndex.HasValue)
            .Select(static node => node.MeshIndex!.Value)
            .ToHashSet();
        if (!Enumerable.Range(meshStart, document.Meshes.Count - meshStart)
                .All(referencedMeshes.Contains))
        {
            return false;
        }

        var primitives = document.Meshes
            .Skip(meshStart)
            .SelectMany(static mesh => mesh.Primitives)
            .ToArray();
        return primitives.Length > 0
               && primitives.Sum(static primitive => primitive.TriangleCount) > 0
               && primitives.All(primitive =>
                   primitive.Skin is { } skin
                   && skin.SkeletonIndex == skeletonIndex
                   && skin.Influences.Length == primitive.Vertices.Length);
    }

    private static bool IsFinite(Matrix4x4 matrix)
    {
        return float.IsFinite(matrix.M11)
               && float.IsFinite(matrix.M12)
               && float.IsFinite(matrix.M13)
               && float.IsFinite(matrix.M14)
               && float.IsFinite(matrix.M21)
               && float.IsFinite(matrix.M22)
               && float.IsFinite(matrix.M23)
               && float.IsFinite(matrix.M24)
               && float.IsFinite(matrix.M31)
               && float.IsFinite(matrix.M32)
               && float.IsFinite(matrix.M33)
               && float.IsFinite(matrix.M34)
               && float.IsFinite(matrix.M41)
               && float.IsFinite(matrix.M42)
               && float.IsFinite(matrix.M43)
               && float.IsFinite(matrix.M44);
    }

    private static PshFile? TryLoadPsxTrafficHierarchy(
        AssetSource levelSource,
        PsxPlacedTrafficSource source)
    {
        if (!source.MeshFile.HasHierarchy)
        {
            return null;
        }

        try
        {
            var pshName = Path.GetFileNameWithoutExtension(source.CompanionName) + ".psh";
            return levelSource.TryReadCompanion(pshName) is { } bytes
                ? PshFile.Parse(bytes)
                : null;
        }
        catch (Exception ex)
        {
            Debug.WriteLine(
                $"Unable to parse optional PSX traffic hierarchy for "
                + $"{source.CompanionName}: {ex.Message}");
            return null;
        }
    }

    /// <summary>
    ///     Places the <c>*_o.psx</c> model bank when it exists: bank objects at
    ///     their authored positions + TRG platform overlay, with items-shared
    ///     meshes redirected onto <paramref name="itemsPlacements" /> and the
    ///     remaining bank objects emitted directly.
    /// </summary>
    private static void PopulatePsxBankLayer(
        ModelDocument document,
        MeshImportRequest request,
        PsxGeometryWriter.PsxGeometryWriterContext geometryContext,
        MeshCompanionResolver.PsxLevelCompanions companions,
        TrgFile? trg,
        PsxItemsBankSubstitution.LoadedItems? items,
        Dictionary<int, List<PsxLevelObjectPlacement>> itemsPlacements,
        IReadOnlySet<uint> suppressHashes,
        PsxMeshFile levelMesh,
        IReadOnlySet<int>? hiddenLevelObjectIndices,
        IReadOnlyList<string>? startupTextureLibraries)
    {
        // The *_o.psx bank is optional and independent of the POWERUP layer: a
        // missing, malformed, or unreadable bank must not prevent the items
        // (pickup) geometry from being emitted, so this layer swallows its own
        // failures rather than aborting the caller.
        try
        {
            var companionName = companions.BankCompanionName;
            if (request.Source.TryReadCompanion(companionName) is not { } companionBytes)
            {
                return;
            }

            // Banks bake colour pulses like every other region: the engine's
            // M3d_RenderSetup ticks M3d_PreprocessPulsingColours for the obj
            // and items regions every frame with NO per-model gate — THPS2
            // proto jals at 0x80095740..70 and Spider-Man final at
            // 0x80076228..58 cover env, obj, and items regions alike. The
            // earlier raw-palette rule misattributed the in-game dark blue of l1a1's "?"
            // to the bank copy — that colour is the ITEMS-region
            // copy's own staggered-blue pulse, and the bank duplicate never
            // reaches output (POWERUP suppression + items substitution).
            // Fire/star art serializes BLACK with the pulse as its only colour
            // source, so the raw palette rendered them black (user report).
            var bank = PsxMeshFile.Parse(companionBytes);
            if (bank == null || PsxGeometryHelpers.UsesCombinedPsxCharacterAssembly(bank))
            {
                return;
            }

            var resolved = PsxLevelObjectPlacementResolver.ResolveDetailed(
                trg, bank, companions.ApplyTriggerOverlay);
            if (resolved.Placements.Count == 0)
            {
                return;
            }

            // "What If?" easter-egg spawns (C_IF_WHAT_IF-guarded PLATFORM
            // nodes, e.g. l2a1's rooftop motorcycle) exist in-game only when
            // the mode is active — gate them behind an opt-in visibility
            // group. Everything the gate removes never reaches the items
            // substitution or the sky classifier.
            var assetHash = QbKey.QbKey.Hash(companions.LevelStem.ToUpperInvariant());
            var bankPlacements = PsxWhatIfContentGate.Apply(
                document, request.VisibilityOverrides, assetHash, resolved);
            if (bankPlacements.Count == 0)
            {
                return;
            }

            var remainingBank = bankPlacements;
            if (items != null
                && PsxItemsBankSubstitution.Split(items.File, bank, bankPlacements, suppressHashes)
                    is { } split)
            {
                MergeItemsPlacements(itemsPlacements, split.ItemsPlacements);
                remainingBank = split.RemainingBankPlacements;
            }

            if (remainingBank.Count > 0)
            {
                // The engine renders backgrounds CAMERA-LOCKED (TRG 0xAB
                // BackgroundCreate; M3d_RenderBackground applies rotation only
                // with translation zeroed) — the sky's bank position is dead
                // data (sksf parks its dome 6,350 units below the level).
                // Anchor the static bake at the registering node (the camera's
                // start) or the level centroid; the in-app viewer re-locks it
                // to the camera per frame.
                // Exact N-Gage TRGs contain no BackgroundCreate registrations.
                // Preserve their bank positions rather than inferring a native
                // camera-locked layer from the shape of a reused PS1 model.
                var sky = NgageSceneProfile.UsesExplicitSkyBindings(request.Source, trg)
                    ? PsxSkyDomeClassifier.ClassifyExplicitRegistrationsOnly(bank, trg)
                    : PsxSkyDomeClassifier.Classify(levelMesh, bank, trg);
                if (sky != null)
                {
                    var anchor = sky.AnchorNodePosition != null
                        ? PsxLevelObjectPlacementResolver.CreateNodeTranslation(
                            sky.AnchorNodePosition, levelMesh.TranslationDivisor)
                        : Matrix4x4.CreateTranslation(
                            PsxSkyDomeClassifier.LevelCentroidGltf(levelMesh));
                    var withSkyAnchors =
                        new Dictionary<int, IReadOnlyList<PsxLevelObjectPlacement>>(remainingBank);
                    foreach (var skyIndex in sky.ObjectIndices)
                    {
                        withSkyAnchors[skyIndex] =
                        [
                            new PsxLevelObjectPlacement(
                                PsxLevelObjectPlacementResolver.BankInstanceNodeIndex, anchor)
                        ];
                    }

                    remainingBank = withSkyAnchors;
                }

                // The per-file detector cannot see a bank face after its TRG
                // placement lands on level geometry. Assemble that exact
                // level+remaining-bank scope here, after What-If gating,
                // items substitution, and sky anchoring have established what
                // this pass will actually emit. Results stay keyed by placement
                // index so a repeated prop is split only where it overlaps.
                IReadOnlyDictionary<PsxPlacedFaceInstanceKey, PsxCoplanarOverlayAssignment>?
                    placedCoplanarOverlays = null;
                try
                {
                    placedCoplanarOverlays =
                        PsxPlacedCoplanarOverlayResolver.FindBankOverlays(
                            levelMesh,
                            bank,
                            remainingBank,
                            sky?.ObjectIndices,
                            hiddenLevelObjectIndices).Assignments;
                }
                catch (Exception ex)
                {
                    // This is optional ordering metadata. A novel transform or
                    // malformed face must never suppress the bank geometry.
                    Debug.WriteLine(
                        $"Unable to resolve placed PSX coplanar overlays: {ex.Message}");
                }

                PsxGeometryWriter.PopulatePsx(
                    document,
                    bank,
                    MeshCompanionResolver.BuildPsxTextureProvider(
                        request.Source, companionName, companionBytes, startupTextureLibraries),
                    nodeNamePrefix: "objects",
                    context: geometryContext,
                    objectPlacements: remainingBank,
                    skyObjectIndices: sky?.ObjectIndices,
                    skyLayerOrder: sky?.LayerOrder,
                    skyColor: sky?.SkyColor,
                    ghostOptions: new PsxGhostEmissionOptions
                    {
                        AssetHash = assetHash,
                        VisibilityOverrides = request.VisibilityOverrides
                    },
                    placedCoplanarOverlays: placedCoplanarOverlays);
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine(
                $"Unable to place optional PSX level-object bank: {ex.Message}");
        }
    }

    private static void MergeItemsPlacements(
        Dictionary<int, List<PsxLevelObjectPlacement>> accumulator,
        IReadOnlyDictionary<int, IReadOnlyList<PsxLevelObjectPlacement>> additions)
    {
        foreach (var (objectIndex, placements) in additions)
        {
            if (!accumulator.TryGetValue(objectIndex, out var list))
            {
                list = [];
                accumulator[objectIndex] = list;
            }

            list.AddRange(placements);
        }
    }

    /// <summary>
    ///     True when the character will be animated and every driving clip is a
    ///     v1 direct-matrix animation (absolute per-part world transforms). Such
    ///     clips need a flat skeleton; a mixed or v2 set keeps the parented one.
    /// </summary>
    private static bool DrivingAnimationsAreV1Absolute(MeshImportRequest request)
    {
        if (request.PsxAnimationClips is { Count: > 0 } clips)
        {
            return clips.All(static clip => clip.Animation.AbsoluteWorldTranslations);
        }

        if (request.PsxDecodedAnimations is { Count: > 0 } animations)
        {
            return animations.All(static entry => entry.Animation.AbsoluteWorldTranslations);
        }

        return false;
    }

    private static ModelDocument ParsePs2Scene(MeshImportRequest request)
    {
        var data = request.Source.ReadBytes();
        var companionTexData = MeshCompanionResolver.ReadTextureCompanion(
            request.Source,
            request.OutputStem,
            Ps2TexExtensions,
            Ps2TexSubdirs,
            request.TexturePath,
            true);
        // Offset-named pak MDLs ride zone dictionaries; skins/scenes ride the
        // DMA-REF-verified scene decoder (both v6 TEX parsers false-accept the
        // other's layout, so the sub-format decides — see BuildPs2TextureProvider).
        var textureProvider = MeshCompanionResolver.BuildPs2TextureProvider(
            companionTexData,
            request.Ps2SubFormat == Ps2SceneSubFormat.PakMdl);
        var tex0Resolver = BuildPs2GeomTex0Resolver(
            companionTexData, request.Ps2SubFormat == Ps2SceneSubFormat.PakSkin);

        if (request.Ps2SubFormat == Ps2SceneSubFormat.PakMdl)
        {
            var geomScene = Ps2GeomFile.ParsePakMdl(data);
            return BuildPs2GeomDocument(
                request.OutputStem,
                geomScene,
                textureProvider,
                tex0Resolver,
                request.CancellationToken);
        }

        var scene = request.Ps2SubFormat switch
        {
            Ps2SceneSubFormat.ThawSkin => ThawPs2SkinFile.Parse(data, companionTexData),
            Ps2SceneSubFormat.PakSkin => ThawPs2SkinFile.ParsePakSkin(data, tex0Resolver),
            _ => Ps2SceneFile.Parse(data)
        };

        var skeleton = request.PreparedSkeleton != null
            ? ResolveCompatiblePreparedMeshSkeleton(request, false)
            : MeshCompanionResolver.TryLoadPs2Skeleton(
                request.Source,
                request.OutputStem,
                request.Ps2SubFormat,
                request.SkeletonPath);
        if (skeleton != null && request.Ps2SubFormat == Ps2SceneSubFormat.ThawSkin)
        {
            var pcBytes = request.Source.TryReadCompanion(request.OutputStem, PcSkinExtensions, PcSkinSubdirs);
            var transferred = pcBytes != null
                ? ThawPs2SkinningTransfer.TryApplyFromBytes(scene, pcBytes, skeleton)
                : null;
            if (transferred is { SkinnedVertexCount: > 0 })
            {
                scene = transferred.Scene;
            }
            else
            {
                skeleton = null;
            }
        }

        var document = ModelDocument.CreateNative(
            request.OutputStem,
            ModelSourceKind.Ps2Scene,
            new Ps2SceneNativeSource(scene, skeleton, textureProvider));

        foreach (var material in scene.Materials)
        {
            var renderMaterial = new RenderMaterial
            {
                Name = QbKey.QbKey.TryResolve(material.Checksum) ?? $"mat_{material.Checksum:X8}"
            };
            renderMaterial.NativeMetadata.Add(new Ps2GsRenderMetadata(
                material.RegAlpha,
                null,
                null,
                null,
                null,
                material.ClampUMode | ((ulong)material.ClampVMode << 2),
                material.TextureChecksum,
                material.GroupChecksum,
                material.AlphaRef,
                "ps2_scene_material"));
            document.Materials.Add(renderMaterial);
        }

        Ps2SceneGeometryWriter.PopulatePs2Scene(document, scene, textureProvider, skeleton);

        if (request.SkaAnimations is { Count: > 0 } ps2Animations && document.Skeletons.Count > 0)
        {
            SkaAnimationWriter.PopulateSkaAnimations(
                document, 0, ps2Animations, boneIndexMap: request.SkaQbKeyBoneMap);
        }

        return document;
    }

    private static ModelDocument ParsePs2Geom(MeshImportRequest request)
    {
        request.CancellationToken.ThrowIfCancellationRequested();
        var scene = Ps2GeomFile.Parse(request.Source.ReadBytes());
        request.CancellationToken.ThrowIfCancellationRequested();

        // Resolve THUG2 before the generic/build-tree texture search. Its authored
        // composition deliberately owns only the exact dictionaries beside the
        // selected main and sky; a malformed PRE mirror must not abort otherwise
        // valid loose-tree composition before that stricter ownership runs.
        if (Thug2Ps2LevelManifest.TryResolve(
                request.Source, out var thug2Composition, request.CancellationToken)
            && thug2Composition != null
            && TryComposeThug2Ps2Level(
                request,
                scene,
                thug2Composition,
                out var thug2Composed))
        {
            return thug2Composed;
        }

        // THUG's selected normal/_net PRE package, rather than the GEOM
        // directory or root WAD namespace, owns every main/sky dictionary.
        // Resolve that exact raw/extracted package before generic stem-based
        // discovery can select the normal package for a network scene.
        if (ThugPs2LevelManifest.TryResolve(
                request.Source, out var thugComposition, request.CancellationToken)
            && thugComposition != null
            && TryComposeThugPs2Level(
                request,
                scene,
                thugComposition,
                out var thugComposed))
        {
            return thugComposed;
        }

        MeshChecksumTextureResolver? textureProvider;
        Ps2Tex0ChecksumResolver? tex0Resolver;
        try
        {
            var companionTexData = MeshCompanionResolver.ReadTextureCompanion(
                request.Source,
                request.OutputStem,
                Ps2TexExtensions,
                Ps2TexSubdirs,
                request.TexturePath,
                true);
            request.CancellationToken.ThrowIfCancellationRequested();
            textureProvider = MeshCompanionResolver.BuildPs2TextureProvider(companionTexData);
            tex0Resolver = BuildPs2GeomTex0Resolver(companionTexData);
        }
        catch (Exception ex) when (ex is InvalidDataException
                                       or IOException
                                       or UnauthorizedAccessException
                                       or OverflowException
                                       or ArgumentException
                                       or FormatException
                                       or InvalidOperationException
                                       or KeyNotFoundException
                                       or IndexOutOfRangeException
                                       or NotSupportedException)
        {
            // Texture dictionaries are optional for geometry access. A damaged
            // automatic or explicit companion leaves the selected GEOM readable
            // and untextured instead of defeating composition's fail-open path.
            Debug.WriteLine($"Unable to parse optional PS2 GEOM texture companion: {ex.Message}");
            textureProvider = null;
            tex0Resolver = null;
        }

        if (request.Source.FileSystemPath is { } scenePath
            && Thps4Ps2LevelManifest.TryResolve(
                scenePath, out var composition, request.CancellationToken)
            && composition != null
            && TryComposeThps4Ps2Level(
                request,
                scene,
                textureProvider,
                tex0Resolver,
                composition,
                out var composed))
        {
            return composed;
        }

        return BuildPs2GeomDocument(
            request.OutputStem,
            scene,
            textureProvider,
            tex0Resolver,
            request.CancellationToken);
    }

    /// <summary>
    ///     THPS4 GEOM leaves carry CGeomNode.texture_checksum = 0; their textures are
    ///     addressed by the GS TEX0 register (TBP/CBP VRAM pointers) embedded in the DMA
    ///     chain. Simulate the engine's LoadTextureGroup VRAM allocation over the
    ///     companion TEX dictionary to map (GroupChecksum, TBP, CBP) back to texture
    ///     checksums. THUG/THUG2 GEOM leaves have non-zero checksums and never consult this.
    ///     Precompiled skins also use the resolver and may opt into a unique indexed-layout
    ///     match when only the CLUT address was relocated; ordinary GEOM callers cannot.
    /// </summary>
    private static Ps2Tex0ChecksumResolver? BuildPs2GeomTex0Resolver(
        byte[]? companionTexData, bool allowRelocatedSkinClut = false)
    {
        if (companionTexData == null)
        {
            return null;
        }

        Dictionary<ulong, uint>? indexedLayouts = allowRelocatedSkinClut ? [] : null;
        var vramMap = Ps2VramAllocator.BuildMapping(companionTexData, indexedLayouts);
        if (vramMap.Count == 0)
        {
            var source = new ZoneTextureCatalog.ZoneTexSource(
                "archive_companion.stex", companionTexData, true);
            return ZoneTextureCatalog.TryBuild([source], out var catalog) && catalog != null
                ? catalog.CreateTex0ChecksumResolver(source.Label)
                : null;
        }

        // TBP+CBP fallback for leaves whose group checksum diverges from the TEX
        // group (only unambiguous addresses resolve, mirroring the diagnostic sim).
        var byTbpCbp = new Dictionary<(uint Tbp, uint Cbp), uint>();
        var ambiguous = new HashSet<(uint Tbp, uint Cbp)>();
        foreach (var ((_, tbp, cbp), checksum) in vramMap)
        {
            if (ambiguous.Contains((tbp, cbp)))
            {
                continue;
            }

            if (byTbpCbp.TryGetValue((tbp, cbp), out var existing))
            {
                if (existing != checksum)
                {
                    byTbpCbp.Remove((tbp, cbp));
                    ambiguous.Add((tbp, cbp));
                }

                continue;
            }

            byTbpCbp[(tbp, cbp)] = checksum;
        }

        return (dmaTex0, groupChecksum) =>
        {
            var key = Ps2VramAllocator.DecodeTex0Key(dmaTex0, groupChecksum);
            if (vramMap.TryGetValue(key, out var checksum))
            {
                return checksum;
            }

            if (byTbpCbp.TryGetValue((key.Tbp, key.Cbp), out checksum))
            {
                return checksum;
            }

            // Precompiled skin CLUT addresses can differ from the companion allocator.
            // Require a unique companion identity with the same authored texture layout;
            // ordinary GEOM/world callers retain their existing exact-address policy.
            return indexedLayouts?.GetValueOrDefault(Ps2VramAllocator.DecodeTex0LayoutKey(dmaTex0)) ?? 0;
        };
    }

    private static ModelDocument BuildPs2GeomDocument(
        string name,
        Ps2GeomScene scene,
        MeshChecksumTextureResolver? textureProvider,
        Ps2Tex0ChecksumResolver? tex0Resolver,
        CancellationToken cancellationToken = default)
    {
        var document = ModelDocument.CreateNative(
            name,
            ModelSourceKind.Ps2Geom,
            new Ps2GeomNativeSource(scene, textureProvider, tex0Resolver));

        AppendPs2GeomMaterials(document, scene, tex0Resolver,
            cancellationToken: cancellationToken);
        Ps2SceneGeometryWriter.PopulatePs2GeomCancellable(
            document,
            scene,
            textureProvider,
            tex0Resolver,
            0,
            null,
            null,
            null,
            cancellationToken);
        return document;
    }

    private static int AppendPs2GeomMaterials(
        ModelDocument document,
        Ps2GeomScene scene,
        Ps2Tex0ChecksumResolver? tex0Resolver,
        string? namePrefix = null,
        CancellationToken cancellationToken = default)
    {
        var firstIndex = document.Materials.Count;
        var prefix = namePrefix ?? string.Empty;
        foreach (var leaf in scene.Leaves)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var textureChecksum = leaf.TextureChecksum != 0
                ? leaf.TextureChecksum
                : tex0Resolver?.Invoke(leaf.DmaTex0, leaf.GroupChecksum);
            var materialName = textureChecksum is > 0
                ? QbKey.QbKey.TryResolve(textureChecksum.Value) ?? $"tex_{textureChecksum.Value:X8}"
                : "default";

            var renderMaterial = new RenderMaterial { Name = prefix + materialName };
            renderMaterial.NativeMetadata.Add(new Ps2GsRenderMetadata(
                leaf.DmaAlpha1,
                leaf.DmaTest1,
                leaf.DmaTex0,
                leaf.DmaTex1,
                leaf.DmaTexa,
                leaf.DmaClamp1,
                textureChecksum,
                leaf.GroupChecksum,
                (int)((leaf.DmaTest1 >> 4) & 0xFF),
                "ps2_geom_leaf",
                leaf.DmaFrame1));
            document.Materials.Add(renderMaterial);
        }

        return firstIndex;
    }

    private static bool TryComposeThps4Ps2Level(
        MeshImportRequest request,
        Ps2GeomScene levelScene,
        MeshChecksumTextureResolver? levelTextureProvider,
        Ps2Tex0ChecksumResolver? levelTex0Resolver,
        Thps4Ps2LevelManifest.Resolved composition,
        out ModelDocument document)
    {
        document = null!;
        try
        {
            request.CancellationToken.ThrowIfCancellationRequested();
            Ps2GeomScene? skyScene = null;
            MeshChecksumTextureResolver? skyTextureProvider = null;
            Ps2Tex0ChecksumResolver? skyTex0Resolver = null;
            if (composition.SkyScenePath != null)
            {
                var skySource = new FileSystemAssetSource(composition.SkyScenePath);
                skyScene = Ps2GeomFile.Parse(skySource.ReadBytes());
                request.CancellationToken.ThrowIfCancellationRequested();
                var skyTextureBytes = MeshCompanionResolver.ReadTextureCompanion(
                    skySource,
                    composition.ManifestEntry.SkyName!,
                    Ps2TexExtensions,
                    Ps2TexSubdirs,
                    searchBuildTree: true);
                skyTextureProvider = MeshCompanionResolver.BuildPs2TextureProvider(skyTextureBytes);
                skyTex0Resolver = BuildPs2GeomTex0Resolver(skyTextureBytes);
            }

            request.CancellationToken.ThrowIfCancellationRequested();
            Ps2GeomScene? shellScene = null;
            MeshChecksumTextureResolver? shellTextureProvider = null;
            Ps2Tex0ChecksumResolver? shellTex0Resolver = null;
            if (composition.OuterShellScenePath != null)
            {
                var shellSource = new FileSystemAssetSource(composition.OuterShellScenePath);
                shellScene = Ps2GeomFile.Parse(shellSource.ReadBytes());
                request.CancellationToken.ThrowIfCancellationRequested();
                var shellTextureBytes = MeshCompanionResolver.ReadTextureCompanion(
                    shellSource,
                    composition.ManifestEntry.OuterShellName!,
                    Ps2TexExtensions,
                    Ps2TexSubdirs,
                    searchBuildTree: true);
                shellTextureProvider = MeshCompanionResolver.BuildPs2TextureProvider(shellTextureBytes);
                shellTex0Resolver = BuildPs2GeomTex0Resolver(shellTextureBytes);
            }

            // Build into a fresh document only after every optional GEOM has
            // parsed. Any later append failure is likewise isolated here, so
            // the caller can rebuild the selected main through its unchanged
            // standalone path without retaining half a sky or shell.
            var composed = ModelDocument.CreateNative(
                request.OutputStem,
                ModelSourceKind.Ps2Geom,
                new Ps2GeomNativeSource(levelScene, levelTextureProvider, levelTex0Resolver));

            // Shipping load_level order is sky, main level, then the optional
            // park-editor outer shell. Separate names keep equal checksums from
            // merging materials or textures across independently loaded scenes.
            if (skyScene != null)
            {
                request.CancellationToken.ThrowIfCancellationRequested();
                var skyMaterialStart = AppendPs2GeomMaterials(
                    composed,
                    skyScene,
                    skyTex0Resolver,
                    "sky__",
                    request.CancellationToken);
                Ps2SceneGeometryWriter.PopulatePs2GeomCancellable(
                    composed,
                    skyScene,
                    skyTextureProvider,
                    skyTex0Resolver,
                    skyMaterialStart,
                    "sky__",
                    new PsxSkyRenderMetadata(LayerIndex: 0),
                    "sky__",
                    request.CancellationToken);
            }

            request.CancellationToken.ThrowIfCancellationRequested();
            var levelMaterialStart = AppendPs2GeomMaterials(
                composed,
                levelScene,
                levelTex0Resolver,
                "level__",
                request.CancellationToken);
            Ps2SceneGeometryWriter.PopulatePs2GeomCancellable(
                composed,
                levelScene,
                levelTextureProvider,
                levelTex0Resolver,
                levelMaterialStart,
                "level__",
                null,
                "level__",
                request.CancellationToken);

            if (shellScene != null)
            {
                request.CancellationToken.ThrowIfCancellationRequested();
                var shellMaterialStart = AppendPs2GeomMaterials(
                    composed,
                    shellScene,
                    shellTex0Resolver,
                    "shell__",
                    request.CancellationToken);
                Ps2SceneGeometryWriter.PopulatePs2GeomCancellable(
                    composed,
                    shellScene,
                    shellTextureProvider,
                    shellTex0Resolver,
                    shellMaterialStart,
                    "shell__",
                    null,
                    "shell__",
                    request.CancellationToken);
            }

            composed.NativeMetadata.Add(new Thps4Ps2LevelCompositionMetadata(
                composition.ManifestEntry.StructureName,
                Path.GetFileName(composition.LevelScenePath),
                composition.SkyScenePath == null
                    ? null
                    : Path.GetFileName(composition.SkyScenePath),
                composition.OuterShellScenePath == null
                    ? null
                    : Path.GetFileName(composition.OuterShellScenePath)));
            document = composed;
            return true;
        }
        catch (Exception ex) when (ex is InvalidDataException
                                       or IOException
                                       or UnauthorizedAccessException
                                       or OverflowException
                                       or ArgumentException
                                       or FormatException
                                       or InvalidOperationException
                                       or KeyNotFoundException
                                       or IndexOutOfRangeException
                                       or NotSupportedException)
        {
            return false;
        }
    }

    private static bool TryComposeThugPs2Level(
        MeshImportRequest request,
        Ps2GeomScene levelScene,
        ThugPs2LevelManifest.Resolved composition,
        out ModelDocument document)
    {
        document = null!;
        try
        {
            request.CancellationToken.ThrowIfCancellationRequested();
            var levelTextureBytes = ReadThugPs2TextureCompanion(
                composition,
                request.OutputStem,
                composition.ManifestEntry.LevelName,
                composition.IsNetworkVariant,
                composition.LevelTexturePath,
                request.TexturePath,
                request.CancellationToken);
            BuildOptionalPs2TextureResolvers(
                levelTextureBytes,
                levelScene,
                "THUG PS2 main",
                request.CancellationToken,
                out var levelTextureProvider,
                out var levelTex0Resolver);

            Ps2GeomScene? skyScene = null;
            MeshChecksumTextureResolver? skyTextureProvider = null;
            Ps2Tex0ChecksumResolver? skyTex0Resolver = null;
            if (composition.SkySource != null)
            {
                var skySource = composition.SkySource;
                var skyBytes = skySource.ReadBytes();
                request.CancellationToken.ThrowIfCancellationRequested();
                skyScene = Ps2GeomFile.Parse(skyBytes);
                request.CancellationToken.ThrowIfCancellationRequested();
                var skyTextureBytes = ReadThugPs2TextureCompanion(
                    composition,
                    composition.ManifestEntry.SkyName!,
                    composition.ManifestEntry.SkyName!,
                    false,
                    composition.SkyTexturePath,
                    null,
                    request.CancellationToken);
                BuildOptionalPs2TextureResolvers(
                    skyTextureBytes,
                    skyScene,
                    "THUG PS2 sky",
                    request.CancellationToken,
                    out skyTextureProvider,
                    out skyTex0Resolver);
            }

            Ps2GeomScene? shellScene = null;
            MeshChecksumTextureResolver? shellTextureProvider = null;
            Ps2Tex0ChecksumResolver? shellTex0Resolver = null;
            if (composition.OuterShellSource != null)
            {
                request.CancellationToken.ThrowIfCancellationRequested();
                var shellSource = composition.OuterShellSource;
                var shellBytes = shellSource.ReadBytes();
                request.CancellationToken.ThrowIfCancellationRequested();
                shellScene = Ps2GeomFile.Parse(shellBytes);
                request.CancellationToken.ThrowIfCancellationRequested();
                var shellTextureBytes = ReadThugPs2TextureCompanion(
                    composition,
                    composition.ManifestEntry.OuterShellName!,
                    composition.ManifestEntry.OuterShellName!,
                    false,
                    composition.OuterShellTexturePath,
                    null,
                    request.CancellationToken);
                BuildOptionalPs2TextureResolvers(
                    shellTextureBytes,
                    shellScene,
                    "THUG PS2 outer shell",
                    request.CancellationToken,
                    out shellTextureProvider,
                    out shellTex0Resolver);
            }

            // Build only after every authored geometry companion has parsed.
            // Optional dictionary failures have already become null providers,
            // so they preserve both geometry layers instead of defeating the
            // composition or borrowing a dictionary from another package.
            var composed = ModelDocument.CreateNative(
                request.OutputStem,
                ModelSourceKind.Ps2Geom,
                new Ps2GeomNativeSource(levelScene, levelTextureProvider, levelTex0Resolver));

            // THUG's load_level script loads the unsuffixed sky first, then the
            // selected normal/_net main. Prefixes preserve separately loaded
            // material and texture namespaces even when checksums coincide.
            if (skyScene != null)
            {
                request.CancellationToken.ThrowIfCancellationRequested();
                var skyMaterialStart = AppendPs2GeomMaterials(
                    composed,
                    skyScene,
                    skyTex0Resolver,
                    "sky__",
                    request.CancellationToken);
                Ps2SceneGeometryWriter.PopulatePs2GeomCancellable(
                    composed,
                    skyScene,
                    skyTextureProvider,
                    skyTex0Resolver,
                    skyMaterialStart,
                    "sky__",
                    new PsxSkyRenderMetadata(LayerIndex: 0),
                    "sky__",
                    request.CancellationToken);
            }

            request.CancellationToken.ThrowIfCancellationRequested();
            var levelMaterialStart = AppendPs2GeomMaterials(
                composed,
                levelScene,
                levelTex0Resolver,
                "level__",
                request.CancellationToken);
            Ps2SceneGeometryWriter.PopulatePs2GeomCancellable(
                composed,
                levelScene,
                levelTextureProvider,
                levelTex0Resolver,
                levelMaterialStart,
                "level__",
                null,
                "level__",
                request.CancellationToken);

            if (shellScene != null)
            {
                request.CancellationToken.ThrowIfCancellationRequested();
                var shellMaterialStart = AppendPs2GeomMaterials(
                    composed,
                    shellScene,
                    shellTex0Resolver,
                    "shell__",
                    request.CancellationToken);
                Ps2SceneGeometryWriter.PopulatePs2GeomCancellable(
                    composed,
                    shellScene,
                    shellTextureProvider,
                    shellTex0Resolver,
                    shellMaterialStart,
                    "shell__",
                    null,
                    "shell__",
                    request.CancellationToken);
            }

            request.CancellationToken.ThrowIfCancellationRequested();
            composed.NativeMetadata.Add(new ThugPs2LevelCompositionMetadata(
                composition.ManifestEntry.StructureName,
                Path.GetFileName(composition.LevelScenePath),
                composition.SkyScenePath == null
                    ? null
                    : Path.GetFileName(composition.SkyScenePath),
                composition.OuterShellScenePath == null
                    ? null
                    : Path.GetFileName(composition.OuterShellScenePath),
                composition.IsNetworkVariant));
            document = composed;
            return true;
        }
        catch (Exception ex) when (ex is InvalidDataException
                                       or IOException
                                       or UnauthorizedAccessException
                                       or OverflowException
                                       or ArgumentException
                                       or FormatException
                                       or InvalidOperationException
                                       or KeyNotFoundException
                                       or IndexOutOfRangeException
                                       or NotSupportedException)
        {
            return false;
        }
    }

    private static bool TryComposeThug2Ps2Level(
        MeshImportRequest request,
        Ps2GeomScene levelScene,
        Thug2Ps2LevelManifest.Resolved composition,
        out ModelDocument document)
    {
        document = null!;
        try
        {
            request.CancellationToken.ThrowIfCancellationRequested();

            // THUG2's extracted tree and root WAD own one dictionary beside each
            // GEOM. Re-resolve the selected main here instead of retaining the
            // standalone parser's opt-in build-tree fallback: a PRE mirror or
            // another level subtree must never provide composition textures.
            var levelTextureBytes = ReadSameOwnerPs2TextureCompanion(
                composition.LevelSource,
                request.CancellationToken);
            request.CancellationToken.ThrowIfCancellationRequested();
            var levelTextureProvider = MeshCompanionResolver.BuildPs2TextureProvider(
                levelTextureBytes);
            var levelTex0Resolver = levelScene.Leaves.Any(static leaf => leaf.TextureChecksum == 0)
                ? BuildPs2GeomTex0Resolver(levelTextureBytes)
                : null;

            var skySource = composition.SkySource;
            var skyBytes = skySource.ReadBytes();
            request.CancellationToken.ThrowIfCancellationRequested();
            var skyScene = Ps2GeomFile.Parse(skyBytes);
            request.CancellationToken.ThrowIfCancellationRequested();
            var skyTextureBytes = ReadSameOwnerPs2TextureCompanion(
                skySource,
                request.CancellationToken);
            request.CancellationToken.ThrowIfCancellationRequested();
            var skyTextureProvider = MeshCompanionResolver.BuildPs2TextureProvider(
                skyTextureBytes);
            var skyTex0Resolver = skyScene.Leaves.Any(static leaf => leaf.TextureChecksum == 0)
                ? BuildPs2GeomTex0Resolver(skyTextureBytes)
                : null;
            request.CancellationToken.ThrowIfCancellationRequested();

            // Do not expose a partial geometry join. The authored sky and any
            // present exact-owner dictionaries are read and parsed before the
            // fresh document exists; a missing dictionary deliberately leaves
            // that layer untextured. Subsequent append failures remain isolated
            // from the selected standalone main.
            var composed = ModelDocument.CreateNative(
                request.OutputStem,
                ModelSourceKind.Ps2Geom,
                new Ps2GeomNativeSource(levelScene, levelTextureProvider, levelTex0Resolver));

            // The shipping load_level scripts load the unsuffixed sky before
            // either the normal or _net main. Independent namespaces preserve
            // equal checksums from the two separately loaded scenes.
            var skyMeshStart = composed.Meshes.Count;
            var skyTriangleStart = composed.TriangleCount;
            var skyMaterialStart = AppendPs2GeomMaterials(
                composed,
                skyScene,
                skyTex0Resolver,
                "sky__",
                request.CancellationToken);
            Ps2SceneGeometryWriter.PopulatePs2GeomCancellable(
                composed,
                skyScene,
                skyTextureProvider,
                skyTex0Resolver,
                skyMaterialStart,
                "sky__",
                new PsxSkyRenderMetadata(LayerIndex: 0),
                "sky__",
                request.CancellationToken);
            if (composed.Meshes.Count == skyMeshStart
                || composed.TriangleCount <= skyTriangleStart
                || composed.Meshes.Skip(skyMeshStart).Any(static mesh =>
                    !mesh.Name.StartsWith("sky__", StringComparison.Ordinal)
                    || mesh.Primitives.Count == 0
                    || mesh.Primitives.Any(static primitive =>
                        primitive.TriangleCount <= 0
                        || primitive.NativeMetadata
                            .OfType<PsxSkyRenderMetadata>()
                            .Count() != 1)))
            {
                throw new InvalidDataException(
                    "THUG2 PS2 authored sky emitted no complete renderable sky layer");
            }

            request.CancellationToken.ThrowIfCancellationRequested();
            var levelMeshStart = composed.Meshes.Count;
            var levelTriangleStart = composed.TriangleCount;
            var levelMaterialStart = AppendPs2GeomMaterials(
                composed,
                levelScene,
                levelTex0Resolver,
                "level__",
                request.CancellationToken);
            Ps2SceneGeometryWriter.PopulatePs2GeomCancellable(
                composed,
                levelScene,
                levelTextureProvider,
                levelTex0Resolver,
                levelMaterialStart,
                "level__",
                null,
                "level__",
                request.CancellationToken);
            if (composed.Meshes.Count == levelMeshStart
                || composed.TriangleCount <= levelTriangleStart
                || composed.Meshes.Skip(levelMeshStart).Any(static mesh =>
                    !mesh.Name.StartsWith("level__", StringComparison.Ordinal)
                    || mesh.Primitives.Count == 0
                    || mesh.Primitives.Any(static primitive =>
                        primitive.TriangleCount <= 0
                        || primitive.NativeMetadata
                            .OfType<PsxSkyRenderMetadata>()
                            .Any())))
            {
                throw new InvalidDataException(
                    "THUG2 PS2 authored main emitted no complete renderable level layer");
            }

            request.CancellationToken.ThrowIfCancellationRequested();
            composed.NativeMetadata.Add(new Thug2Ps2LevelCompositionMetadata(
                composition.ManifestEntry.StructureName,
                Path.GetFileName(composition.LevelScenePath),
                Path.GetFileName(composition.SkyScenePath),
                composition.IsNetworkVariant));
            document = composed;
            return true;
        }
        catch (Exception ex) when (ex is InvalidDataException
                                       or IOException
                                       or UnauthorizedAccessException
                                       or OverflowException
                                       or ArgumentException
                                       or FormatException
                                       or InvalidOperationException
                                       or KeyNotFoundException
                                       or IndexOutOfRangeException
                                       or NotSupportedException)
        {
            return false;
        }
    }

    private static byte[]? ReadSameOwnerPs2TextureCompanion(
        AssetSource sceneSource,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var sceneName = Path.GetFileName(sceneSource.EntryName);
        if (!sceneName.EndsWith(".geom.ps2", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException("THUG2 PS2 scene has no canonical GEOM suffix");
        }

        var stem = sceneName[..^".geom.ps2".Length];
        var expectedName = stem + ".tex.ps2";

        if (sceneSource.FileSystemPath is { } scenePath)
        {
            var directory = Path.GetDirectoryName(Path.GetFullPath(scenePath));
            if (directory == null || !Directory.Exists(directory))
            {
                return null;
            }

            string? match = null;
            foreach (var candidate in Directory.EnumerateFiles(directory))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!Path.GetFileName(candidate).Equals(
                        expectedName, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (match != null)
                {
                    throw new InvalidDataException(
                        $"Ambiguous same-owner THUG2 PS2 texture companion: {expectedName}");
                }

                match = candidate;
            }

            if (match == null)
            {
                return null;
            }

            var bytes = File.ReadAllBytes(match);
            cancellationToken.ThrowIfCancellationRequested();
            return bytes;
        }

        if (sceneSource is not ArchiveAssetSource archive)
        {
            return null;
        }

        var selectedDirectory = ArchiveEntryDirectory(archive.Entry);
        ArchiveEntry? archiveMatch = null;
        foreach (var candidate in archive.Backend.Entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!ArchiveEntryBasename(candidate).Equals(
                    expectedName, StringComparison.OrdinalIgnoreCase)
                || !ArchiveEntryDirectory(candidate).Equals(
                    selectedDirectory, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (archiveMatch != null)
            {
                throw new InvalidDataException(
                    $"Ambiguous same-owner THUG2 PS2 texture companion: {expectedName}");
            }

            archiveMatch = candidate;
        }

        if (archiveMatch == null)
        {
            return null;
        }

        var archiveBytes = archive.Backend.ReadEntryBytes(archiveMatch);
        cancellationToken.ThrowIfCancellationRequested();
        return archiveBytes;
    }

    private static string ArchiveEntryBasename(ArchiveEntry entry)
    {
        var normalized = entry.FullName.Replace('\\', '/').Trim('/');
        var separator = normalized.LastIndexOf('/');
        return separator < 0 ? normalized : normalized[(separator + 1)..];
    }

    private static string ArchiveEntryDirectory(ArchiveEntry entry)
    {
        var normalized = entry.FullName.Replace('\\', '/').Trim('/');
        var separator = normalized.LastIndexOf('/');
        return separator < 0 ? string.Empty : normalized[..separator];
    }

    private static byte[]? ReadThugPs2TextureCompanion(
        ThugPs2LevelManifest.Resolved composition,
        string stem,
        string assetName,
        bool isNetworkAsset,
        string? packagedTexturePath,
        string? explicitPath,
        CancellationToken cancellationToken)
    {
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            var selectedExplicitPath = MeshCompanionResolver.ResolveExplicitPath(
                explicitPath,
                stem,
                Ps2TexExtensions,
                Ps2TexSubdirs);
            byte[]? bytes;
            if (selectedExplicitPath != null)
            {
                bytes = File.ReadAllBytes(selectedExplicitPath);
            }
            else
            {
                byte[]? extractedBytes = null;
                if (packagedTexturePath != null)
                {
                    extractedBytes = File.ReadAllBytes(packagedTexturePath);
                }

                cancellationToken.ThrowIfCancellationRequested();

                var rawBytes = ThugPs2LevelManifest.ReadRawPackagedTexture(
                    composition,
                    assetName,
                    isNetworkAsset,
                    out _,
                    cancellationToken);
                if (extractedBytes != null && rawBytes != null
                                           && !extractedBytes.AsSpan().SequenceEqual(rawBytes))
                {
                    throw new InvalidDataException(
                        "THUG PS2 extracted and raw PRE dictionaries disagree");
                }

                bytes = rawBytes ?? extractedBytes;
            }

            cancellationToken.ThrowIfCancellationRequested();
            return bytes;
        }
        catch (Exception ex) when (ex is InvalidDataException
                                       or IOException
                                       or UnauthorizedAccessException
                                       or OverflowException
                                       or ArgumentException
                                       or FormatException
                                       or InvalidOperationException
                                       or KeyNotFoundException
                                       or IndexOutOfRangeException
                                       or NotSupportedException)
        {
            Debug.WriteLine($"Unable to read optional THUG PS2 texture companion: {ex.Message}");
            return null;
        }
    }

    private static void BuildOptionalPs2TextureResolvers(
        byte[]? textureBytes,
        Ps2GeomScene scene,
        string layerName,
        CancellationToken cancellationToken,
        out MeshChecksumTextureResolver? textureProvider,
        out Ps2Tex0ChecksumResolver? tex0Resolver)
    {
        textureProvider = null;
        tex0Resolver = null;
        if (textureBytes == null)
        {
            return;
        }

        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            textureProvider = MeshCompanionResolver.BuildPs2TextureProvider(textureBytes);
            if (scene.Leaves.Any(static leaf => leaf.TextureChecksum == 0))
            {
                tex0Resolver = BuildPs2GeomTex0Resolver(textureBytes);
            }

            cancellationToken.ThrowIfCancellationRequested();
        }
        catch (Exception ex) when (ex is InvalidDataException
                                       or IOException
                                       or UnauthorizedAccessException
                                       or OverflowException
                                       or ArgumentException
                                       or FormatException
                                       or InvalidOperationException
                                       or KeyNotFoundException
                                       or IndexOutOfRangeException
                                       or NotSupportedException)
        {
            Debug.WriteLine($"Unable to parse optional {layerName} texture companion: {ex.Message}");
            textureProvider = null;
            tex0Resolver = null;
        }
    }

    private static ModelDocument ParsePs2Worldzone(MeshImportRequest request)
    {
        var document = ModelDocument.CreateNative(
            request.OutputStem,
            ModelSourceKind.Ps2Worldzone,
            new Ps2WorldzoneNativeSource(request.Source));

        var pakBytes = request.Source.ReadBytes();
        var texPath = request.TexturePath ?? request.Source.FileSystemPath;
        var textureSourceHint = request.TexturePath ?? request.Source.FileSystemPath;
        MeshChecksumTextureResolver? textureProvider = null;
        Ps2TexaTextureResolver? texaTextureProvider = null;
        Ps2Tex0ChecksumResolver? tex0Resolver = null;
        ZoneTextureCatalog? textureCatalog;

        if (texPath == null && request.Source is ArchiveAssetSource archiveSource)
        {
            // Worldzone PAK nested inside a parent archive (e.g. DATAP.WAD): pool the
            // entry itself plus its same-directory sibling PAKs for texture lookup,
            // mirroring the sibling-file scan used for on-disk worldzone PAKs.
            var byteSources = ZoneTextureProviderBuilder.GetTexByteSources(
                archiveSource.Backend, archiveSource.Entry);
            if (ZoneTextureCatalog.TryBuild(byteSources, out textureCatalog) && textureCatalog != null)
            {
                textureSourceHint = archiveSource.Entry.FullName;
            }
        }
        else
        {
            ZoneTextureCatalog.TryBuild(texPath, out textureCatalog);
        }

        if (textureCatalog != null)
        {
            textureProvider = textureCatalog.CreateTextureResolver();
            texaTextureProvider = textureCatalog.CreateTexaAwareTextureResolver();
            tex0Resolver = textureCatalog.CreateTex0ChecksumResolver(textureSourceHint);
        }

        var debugCollector = request.WorldzoneDebugDirectory != null
            ? new Ps2GeomDebugCollector()
            : null;

        Ps2WorldzoneGeometryWriter.PopulatePs2Worldzone(
            document,
            pakBytes,
            request.Source.EntryName,
            textureProvider,
            texaTextureProvider,
            tex0Resolver,
            textureCatalog,
            textureSourceHint,
            request.WorldzoneTimeOfDay,
            request.WorldzoneScale,
            debugCollector: debugCollector,
            visibilityOverrides: request.VisibilityOverrides);

        if (debugCollector != null && request.WorldzoneDebugDirectory != null)
        {
            Ps2WorldzoneDebugDump.Write(
                request.WorldzoneDebugDirectory,
                request.OutputStem,
                debugCollector,
                textureCatalog);
        }

        return document;
    }

    private static ModelDocument ParseXbxScene(MeshImportRequest request)
    {
        var data = request.Source.ReadBytes();
        var isThps4PcDat = Thps4PcDatSceneFile.IsCandidateFileName(request.FileName);
        var isNgc = NgcSceneFile.IsNgcScene(data);
        var nextGenRoute = NextGenSceneFile.IsNextGenScene(data)
            ? NextGenSceneAssetRouter.Parse(
                request.FileName,
                data,
                request.Source)
            : null;
        var isThawXenSkin = nextGenRoute?.IsExactThawXenSkin == true;
        PspLevelFile? pspLevel = null;
        PspGeMeshFile? pspMesh = null;
        if (request.FileName.EndsWith(PspLevelFile.Suffix, StringComparison.OrdinalIgnoreCase))
        {
            pspLevel = PspLevelFile.Parse(data);
        }
        else if (!isThps4PcDat)
        {
            _ = PspGeMeshFile.TryParse(data, out pspMesh);
        }

        var scene = true switch
        {
            _ when isThps4PcDat => Thps4PcDatSceneFile.Parse(data),
            _ when pspLevel != null => pspLevel.Scene,
            _ when pspMesh != null => pspMesh.Scene,
            _ when nextGenRoute != null => nextGenRoute.Scene,
            _ when isNgc => NgcSceneFile.Parse(data),
            _ when ThawSceneFile.IsThawScene(data) => ThawSceneFile.Parse(data),
            _ => XbxSceneFile.Parse(data)
        };
        MeshChecksumTextureResolver? textureProvider = (pspLevel, pspMesh) switch
        {
            ({ } level, _) => level.ResolveTexture,
            (_, { } mesh) => mesh.ResolveTexture,
            _ => null
        };
        if (pspLevel == null && pspMesh == null)
        {
            var textureStem = isThps4PcDat
                ? MeshTypeDetector.GetStem(request.FileName)
                : request.OutputStem;
            textureProvider = (isThawXenSkin, isNgc) switch
            {
                (true, _) => MeshCompanionResolver.BuildThawXenSkinTextureProvider(
                    request.Source, request.FileName),
                (_, true) => MeshCompanionResolver.BuildNgcSceneTextureProvider(
                    request.Source, request.OutputStem, request.TexturePath),
                _ => MeshCompanionResolver.BuildXbxSceneTextureProvider(
                    request.Source, textureStem, request.TexturePath)
            };
        }

        if (isThps4PcDat
            && request.Source.FileSystemPath is { } scenePath
            && Thps4PcLevelManifest.TryResolve(scenePath, out var composition)
            && composition != null
            && TryComposeThps4PcLevel(
                request,
                scene,
                textureProvider,
                composition,
                out var composed))
        {
            return composed;
        }

        if (!isThps4PcDat
            && XbxSceneFile.IsXbxScene(data)
            && request.Source.FileSystemPath is { } thug2ScenePath
            && Thug2XbxLevelManifest.TryResolve(
                thug2ScenePath,
                out var thug2Composition,
                request.CancellationToken)
            && thug2Composition != null
            && TryComposeThug2XbxLevel(
                request,
                scene,
                thug2Composition,
                out var thug2Composed))
        {
            return thug2Composed;
        }

        if (pspLevel != null
            && request.Source.FileSystemPath is { } pspLevelPath
            && PspLevelCompositionManifest.TryResolve(
                pspLevelPath,
                out var pspComposition,
                request.CancellationToken)
            && pspComposition != null
            && TryComposePspLevel(request, pspLevel, pspComposition, out var pspComposed))
        {
            return pspComposed;
        }

        var document = ModelDocument.CreateNative(
            request.OutputStem,
            ModelSourceKind.XbxScene,
            new XbxSceneNativeSource(scene, textureProvider));

        AppendXbxMaterials(document, scene);

        var isLaterXenSkin = nextGenRoute?.IsExactLaterXenSkin == true;
        var isLaterPs3Skin = nextGenRoute?.IsExactLaterPs3Skin == true;
        var skeletonDomain = ResolveSkeletonDomain(pspMesh, isThawXenSkin, isLaterXenSkin, isLaterPs3Skin);
        var explicitSkeleton = ResolveExplicitXbxSkeleton(request, skeletonDomain);
        PspCutAnimationImport.Prepared? pspAnimations = null;
        if (request.IncludeAllPspCutAnimations || request.PspCutAnimationIndices is { Count: > 0 })
        {
            if (pspMesh == null)
            {
                throw new InvalidDataException("PSP CUT animation selection requires a native PSP skin.");
            }

            pspAnimations = PspCutAnimationImport.Prepare(request, pspMesh);
            explicitSkeleton = pspAnimations.Skeleton;
        }

        var isStandalonePspSky = pspLevel != null
                                 && PspLevelFile.IsStandaloneSkyFileName(request.FileName);
        XbxGeometryWriter.PopulateXbxScene(
            document,
            scene,
            textureProvider,
            request.WorldzoneScale,
            explicitSkeleton,
            namePrefix: isStandalonePspSky ? "sky__" : null,
            primitiveMetadata: isStandalonePspSky
                ? new PsxSkyRenderMetadata(LayerIndex: 0)
                : null);

        if (pspLevel != null)
        {
            AttachPspLevelMipImages(document, pspLevel, 0);
        }

        if (pspMesh != null)
        {
            // This lookup is confined to this exact parsed native payload.
            // Its local resource checksums are not cross-file ownership keys.
            var nativeTextures = pspMesh.Textures.ToDictionary(texture => texture.Checksum);
            foreach (var texture in document.Textures)
            {
                if (texture.NativeChecksum is { } checksum
                    && nativeTextures.TryGetValue(checksum, out var nativeTexture))
                {
                    texture.NativePspMipLevels = nativeTexture.MipLevels;
                    PspGeMipChainExport.Validate(texture);
                }
            }
        }

        if (pspAnimations is { Animations.Count: > 0 })
        {
            if (document.Skeletons.Count != 1)
            {
                throw new InvalidDataException("The authored PSP animation rig did not bind to its complete skin.");
            }

            SkaAnimationWriter.PopulateSkaAnimations(document, 0, pspAnimations.Animations,
                preserveConstantChannels: true, resetScaleToIdentity: true);
        }

        if ((isThawXenSkin || isLaterXenSkin || isLaterPs3Skin)
            && request.SkaAnimations is { Count: > 0 } xenAnimations)
        {
            if (document.Skeletons.Count == 0)
            {
                throw new InvalidDataException(
                    "Native SKA animation export requires an exact compatible target mesh rig.");
            }

            if (isLaterXenSkin || isLaterPs3Skin)
            {
                var sourceName = request.SkaSourceSkeletonSourceName ?? string.Empty;
                var hasExactSource = request.SkaQbKeyBoneMap is { } laterBoneMap
                                     && laterBoneMap.MappedBoneCount == laterBoneMap.SourceBoneCount
                                     && explicitSkeleton != null
                                     && laterBoneMap.MatchesTarget(explicitSkeleton)
                                     && (isLaterXenSkin
                                         ? request is { SkaSourceSkeletonIsExactLaterXen: true, SkaSourceSkeletonIsExactLaterPs3: false }
                                           && sourceName.EndsWith(
                                               ".ske.xen", StringComparison.OrdinalIgnoreCase)
                                         : request is { SkaSourceSkeletonIsExactLaterPs3: true, SkaSourceSkeletonIsExactLaterXen: false }
                                           && sourceName.EndsWith(
                                               ".ske.ps3", StringComparison.OrdinalIgnoreCase));
                if (!hasExactSource)
                {
                    throw new InvalidDataException(
                        "Later-native Project 8 animation export requires a platform-matching exact "
                        + "later source rig and a complete exact QbKey bone map; track count or "
                        + "a partial retarget is insufficient.");
                }

                if (xenAnimations.Any(static item =>
                        !item.Animation.IsNextGenWrappedFormat || item.Animation.Version != 0x28))
                {
                    throw new InvalidDataException(
                        "This later-native animation route is proven only for Project 8 v0x28 "
                        + "wrapped SKAs; Proving Ground v0x48 clips remain disabled.");
                }
            }

            SkaAnimationWriter.PopulateSkaAnimations(
                document, 0, xenAnimations, boneIndexMap: request.SkaQbKeyBoneMap);
        }

        // GE ALPHABLENDENABLE is authoritative even when the base texture is
        // opaque: PSP levels also modulate alpha per vertex. The generic Xbox
        // material path quite reasonably uses the texture alpha histogram, so
        // restore the explicit PSP state after it has registered textures.
        if (pspLevel != null)
        {
            for (var i = 0; i < scene.Materials.Length && i < document.Materials.Count; i++)
            {
                if (scene.Materials[i].Sorted)
                {
                    document.Materials[i].AlphaMode = ModelAlphaMode.Blend;
                }
            }
        }

        return document;
    }

    private static bool TryComposeThug2XbxLevel(
        MeshImportRequest request,
        XbxScene.XbxScene levelScene,
        Thug2XbxLevelManifest.Resolved composition,
        out ModelDocument document)
    {
        document = null!;
        try
        {
            request.CancellationToken.ThrowIfCancellationRequested();
            var skyScene = XbxSceneFile.Parse(composition.SkyScenePath);
            var skySource = new FileSystemAssetSource(composition.SkyScenePath);
            var skyTextureProvider = MeshCompanionResolver.BuildXbxSceneTextureProvider(
                skySource,
                composition.ManifestEntry.SkyName,
                composition.SkyTexturePath);
            // A fingerprinted manifest owner must use its fingerprinted TEX.
            // The request's generic/explicit texture path is valid for standalone
            // conversion, but cannot override this authored level composition.
            var effectiveLevelTextureProvider =
                MeshCompanionResolver.BuildXbxSceneTextureProvider(
                    new FileSystemAssetSource(composition.LevelScenePath),
                    composition.ManifestEntry.LevelName
                    + (composition.IsNetworkVariant ? "_net" : string.Empty),
                    composition.LevelTexturePath);
            if (effectiveLevelTextureProvider == null || skyTextureProvider == null)
            {
                return false;
            }

            var composed = ModelDocument.CreateNative(
                request.OutputStem,
                ModelSourceKind.XbxScene,
                new XbxSceneNativeSource(levelScene, effectiveLevelTextureProvider));

            // THUG2's load contract mounts the shared unsuffixed sky before the
            // selected normal/_net main. Prefix materials, textures, and nodes
            // independently so duplicate checksums retain both authored banks.
            var skyMaterialStart = AppendXbxMaterials(composed, skyScene, "sky__");
            XbxGeometryWriter.PopulateXbxScene(
                composed,
                skyScene,
                skyTextureProvider,
                request.WorldzoneScale,
                materialStartIndex: skyMaterialStart,
                namePrefix: "sky__",
                primitiveMetadata: new PsxSkyRenderMetadata(LayerIndex: 0),
                textureNamePrefix: "sky__");
            if (composed.TriangleCount <= 0)
            {
                return false;
            }

            var skyTriangles = composed.TriangleCount;
            var levelMaterialStart = AppendXbxMaterials(composed, levelScene, "level__");
            var explicitSkeleton = ResolveExplicitXbxSkeleton(
                request, XbxMeshSkeletonDomain.Legacy);
            XbxGeometryWriter.PopulateXbxScene(
                composed,
                levelScene,
                effectiveLevelTextureProvider,
                request.WorldzoneScale,
                explicitSkeleton,
                levelMaterialStart,
                "level__",
                textureNamePrefix: "level__");
            if (composed.TriangleCount <= skyTriangles)
            {
                return false;
            }

            composed.NativeMetadata.Add(new Thug2XbxLevelCompositionMetadata(
                SourceLayoutName(composition.SourceLayout),
                composition.BuildLabel,
                composition.ManifestEntry.StructureName,
                Path.GetFileName(composition.LevelScenePath),
                Path.GetFileName(composition.SkyScenePath),
                composition.IsNetworkVariant));
            document = composed;
            return true;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is InvalidDataException
                                       or IOException
                                       or UnauthorizedAccessException
                                       or OverflowException
                                       or ArgumentException
                                       or IndexOutOfRangeException
                                       or KeyNotFoundException
                                       or NotSupportedException)
        {
            // Composition is optional enrichment of an already valid main.
            // Any damaged sky/TEX or conversion failure returns to the existing
            // standalone path without publishing a partially composed document.
            return false;
        }

        static string SourceLayoutName(Thug2XbxLevelManifest.Layout layout)
        {
            return layout switch
            {
                Thug2XbxLevelManifest.Layout.XboxExtractedPre => "xbox_pre",
                Thug2XbxLevelManifest.Layout.WindowsExtractedPre => "windows_pre",
                Thug2XbxLevelManifest.Layout.WindowsDirect => "windows_direct",
                _ => throw new ArgumentOutOfRangeException(nameof(layout), layout, null)
            };
        }
    }

    private static bool TryComposeThps4PcLevel(
        MeshImportRequest request,
        XbxScene.XbxScene levelScene,
        MeshChecksumTextureResolver? levelTextureProvider,
        Thps4PcLevelManifest.Resolved composition,
        out ModelDocument document)
    {
        document = null!;
        if (composition.SkyScenePath == null)
        {
            return false;
        }

        XbxScene.XbxScene skyScene;
        XbxScene.XbxScene? shellScene = null;
        MeshChecksumTextureResolver? skyTextureProvider;
        MeshChecksumTextureResolver? shellTextureProvider = null;
        try
        {
            skyScene = Thps4PcDatSceneFile.Parse(composition.SkyScenePath);
            var skySource = new FileSystemAssetSource(composition.SkyScenePath);
            skyTextureProvider = MeshCompanionResolver.BuildXbxSceneTextureProvider(
                skySource,
                composition.ManifestEntry.SkyName!);

            if (composition.OuterShellScenePath != null)
            {
                shellScene = Thps4PcDatSceneFile.Parse(composition.OuterShellScenePath);
                var shellSource = new FileSystemAssetSource(composition.OuterShellScenePath);
                shellTextureProvider = MeshCompanionResolver.BuildXbxSceneTextureProvider(
                    shellSource,
                    composition.ManifestEntry.OuterShellName!);
            }
        }
        catch (Exception ex) when (ex is InvalidDataException
                                       or IOException
                                       or UnauthorizedAccessException
                                       or OverflowException
                                       or ArgumentException
                                       or IndexOutOfRangeException
                                       or NotSupportedException)
        {
            // Authored composition is an enhancement to a valid standalone
            // level. A damaged/missing optional scene or texture must not make
            // the selected main scene unreadable.
            return false;
        }

        document = ModelDocument.CreateNative(
            request.OutputStem,
            ModelSourceKind.XbxScene,
            new XbxSceneNativeSource(levelScene, levelTextureProvider));

        // Shipping load_level order is sky, level, then optional outer shell.
        // Prefixing/tagging the sky feeds the shared camera-locked backdrop
        // renderer while retaining the scene's own material draw ordering.
        var skyMaterialStart = AppendXbxMaterials(document, skyScene);
        XbxGeometryWriter.PopulateXbxScene(
            document,
            skyScene,
            skyTextureProvider,
            request.WorldzoneScale,
            materialStartIndex: skyMaterialStart,
            namePrefix: "sky__",
            primitiveMetadata: new PsxSkyRenderMetadata(LayerIndex: 0));

        var levelMaterialStart = AppendXbxMaterials(document, levelScene);
        var explicitSkeleton = request.PreparedSkeleton != null
            ? ResolveCompatiblePreparedMeshSkeleton(request, false)
            : TryLoadExplicitXbxSkeleton(request.SkeletonPath, request.OutputStem);
        XbxGeometryWriter.PopulateXbxScene(
            document,
            levelScene,
            levelTextureProvider,
            request.WorldzoneScale,
            explicitSkeleton,
            levelMaterialStart);

        if (shellScene != null)
        {
            var shellMaterialStart = AppendXbxMaterials(document, shellScene);
            XbxGeometryWriter.PopulateXbxScene(
                document,
                shellScene,
                shellTextureProvider,
                request.WorldzoneScale,
                materialStartIndex: shellMaterialStart,
                namePrefix: "shell__");
        }

        document.NativeMetadata.Add(new Thps4PcLevelCompositionMetadata(
            composition.ManifestEntry.StructureName,
            Path.GetFileName(composition.LevelScenePath),
            Path.GetFileName(composition.SkyScenePath),
            composition.OuterShellScenePath == null
                ? null
                : Path.GetFileName(composition.OuterShellScenePath)));
        return true;
    }

    private static bool TryComposePspLevel(
        MeshImportRequest request,
        PspLevelFile level,
        PspLevelCompositionManifest.Resolved composition,
        out ModelDocument document)
    {
        document = null!;
        PspLevelFile? sky = null;
        PspLevelFile? shell = null;
        try
        {
            if (composition.SkyScenePath != null)
            {
                sky = PspLevelFile.Parse(File.ReadAllBytes(composition.SkyScenePath));
            }

            if (composition.OuterShellScenePath != null)
            {
                shell = PspLevelFile.Parse(File.ReadAllBytes(composition.OuterShellScenePath));
            }

            var levelProvider = new MeshChecksumTextureResolver(level.ResolveTexture);
            document = ModelDocument.CreateNative(
                request.OutputStem,
                ModelSourceKind.XbxScene,
                new XbxSceneNativeSource(level.Scene, levelProvider));

            if (sky != null)
            {
                var skyProvider = new MeshChecksumTextureResolver(sky.ResolveTexture);
                var skyMaterialStart = AppendXbxMaterials(document, sky.Scene, "sky__");
                var skyTextureStart = document.Textures.Count;
                XbxGeometryWriter.PopulateXbxScene(
                    document,
                    sky.Scene,
                    skyProvider,
                    request.WorldzoneScale,
                    materialStartIndex: skyMaterialStart,
                    namePrefix: "sky__",
                    primitiveMetadata: new PsxSkyRenderMetadata(LayerIndex: 0),
                    textureNamePrefix: "sky__");
                AttachPspLevelMipImages(document, sky, skyTextureStart);
                RestorePspSortedAlpha(document, sky.Scene, skyMaterialStart);
            }

            var levelMaterialStart = AppendXbxMaterials(document, level.Scene, "level__");
            var explicitSkeleton = request.PreparedSkeleton != null
                ? ResolveCompatiblePreparedMeshSkeleton(request, false)
                : TryLoadExplicitXbxSkeleton(request.SkeletonPath, request.OutputStem);
            var levelTextureStart = document.Textures.Count;
            XbxGeometryWriter.PopulateXbxScene(
                document,
                level.Scene,
                levelProvider,
                request.WorldzoneScale,
                explicitSkeleton,
                levelMaterialStart,
                "level__",
                textureNamePrefix: "level__");
            AttachPspLevelMipImages(document, level, levelTextureStart);
            RestorePspSortedAlpha(document, level.Scene, levelMaterialStart);

            if (shell != null)
            {
                var shellProvider = new MeshChecksumTextureResolver(shell.ResolveTexture);
                var shellMaterialStart = AppendXbxMaterials(document, shell.Scene, "shell__");
                var shellTextureStart = document.Textures.Count;
                XbxGeometryWriter.PopulateXbxScene(
                    document,
                    shell.Scene,
                    shellProvider,
                    request.WorldzoneScale,
                    materialStartIndex: shellMaterialStart,
                    namePrefix: "shell__",
                    textureNamePrefix: "shell__");
                AttachPspLevelMipImages(document, shell, shellTextureStart);
                RestorePspSortedAlpha(document, shell.Scene, shellMaterialStart);
            }

            document.NativeMetadata.Add(new PspLevelCompositionMetadata(
                composition.Game == PspLevelCompositionManifest.Game.Thug2Remix
                    ? "thug2_remix"
                    : "project_8",
                composition.ManifestEntry.StructureName,
                Path.GetFileName(composition.LevelScenePath),
                composition.SkyScenePath == null ? null : Path.GetFileName(composition.SkyScenePath),
                composition.OuterShellScenePath == null
                    ? null
                    : Path.GetFileName(composition.OuterShellScenePath),
                composition.IsNetworkVariant));
            return true;
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException
                                       or UnauthorizedAccessException or OverflowException
                                       or ArgumentException or IndexOutOfRangeException
                                       or NotSupportedException)
        {
            // Composition is optional enrichment. A missing or damaged sky or
            // shell must leave the already parsed selected scene standalone.
            document = null!;
            return false;
        }
    }

    private static void AttachPspLevelMipImages(
        ModelDocument document,
        PspLevelFile owner,
        int firstTexture)
    {
        // Local resource checksums restart in each level container. Restrict
        // this join to textures just appended by this exact main/sky/shell.
        // Equal base PNGs or checksums in another layer do not prove ownership.
        var nativeTextures = owner.Textures.ToDictionary(static texture => texture.Checksum);
        for (var index = firstTexture; index < document.Textures.Count; index++)
        {
            var texture = document.Textures[index];
            if (texture.NativeChecksum is not { } checksum
                || !nativeTextures.TryGetValue(checksum, out var nativeTexture))
            {
                throw new InvalidDataException("PSP level texture lost its exact mip resource owner.");
            }

            texture.NativePspMipLevels = nativeTexture.MipLevels;
            PspGeMipChainExport.Validate(texture);
        }
    }

    private static void RestorePspSortedAlpha(
        ModelDocument document,
        XbxScene.XbxScene scene,
        int materialStartIndex)
    {
        for (var index = 0;
             index < scene.Materials.Length && materialStartIndex + index < document.Materials.Count;
             index++)
        {
            if (scene.Materials[index].Sorted)
            {
                document.Materials[materialStartIndex + index].AlphaMode = ModelAlphaMode.Blend;
            }
        }
    }

    private static int AppendXbxMaterials(
        ModelDocument document,
        XbxScene.XbxScene scene,
        string? namePrefix = null)
    {
        var firstIndex = document.Materials.Count;
        foreach (var material in scene.Materials)
        {
            var firstTexture = material.Passes.Length > 0
                ? material.Passes[0].TextureChecksum
                : (uint?)null;
            var renderMaterial = new RenderMaterial
            {
                Name = (namePrefix ?? string.Empty) +
                       (QbKey.QbKey.TryResolve(material.Checksum) ?? $"mat_{material.Checksum:X8}")
            };
            if (material.PspGe is { } pspGe)
            {
                renderMaterial.NativeMetadata.Add(
                    new PspGeMaterialRenderMetadata(material.Checksum, firstTexture, pspGe));
            }
            else if (material.ThawXenV3 is { } thawXenV3)
            {
                renderMaterial.NativeMetadata.Add(
                    ThawXenV3MaterialRenderMetadata.From(material.Checksum, thawXenV3));
            }
            else
            {
                renderMaterial.NativeMetadata.Add(new XbxMaterialRenderMetadata(
                    material.Checksum,
                    material.NameChecksum,
                    material.AlphaCutoff,
                    material.Sorted,
                    material.DrawOrder,
                    material.ZBias,
                    firstTexture,
                    material.Passes.Length > 0 ? material.Passes[0].BlendMode : 0,
                    material.Passes.Length > 0 ? material.Passes[0].FixedAlpha : 0,
                    material.Passes.Length));
            }

            document.Materials.Add(renderMaterial);
        }

        return firstIndex;
    }

    private static Ps2Skeleton? ResolveExplicitXbxSkeleton(
        MeshImportRequest request,
        XbxMeshSkeletonDomain domain)
    {
        if (request.PreparedSkeleton != null)
        {
            return ResolveCompatiblePreparedMeshSkeleton(request, domain);
        }

        return TryLoadExplicitXbxSkeleton(
            request.SkeletonPath,
            request.OutputStem,
            domain);
    }

    /// <summary>
    ///     Keeps caller-prepared mesh rigs in the same provenance domains as
    ///     filesystem-selected rigs. A next-generation skeleton binds only when
    ///     the target has the matching strict THAW Xen, later Xen, or Project 8
    ///     PS3 native-skin verdict and the caller retained the corresponding exact
    ///     content verdict plus platform suffix. Unannotated prepared rigs preserve
    ///     the established legacy contract.
    /// </summary>
    internal static Ps2Skeleton? ResolveCompatiblePreparedMeshSkeleton(
        MeshImportRequest request,
        bool requireThawXen)
    {
        return ResolveCompatiblePreparedMeshSkeleton(
            request,
            requireThawXen
                ? XbxMeshSkeletonDomain.ThawXen
                : XbxMeshSkeletonDomain.Legacy);
    }

    internal static Ps2Skeleton? ResolveCompatiblePreparedMeshSkeleton(
        MeshImportRequest request,
        XbxMeshSkeletonDomain domain)
    {
        if (request.PreparedSkeleton == null)
        {
            return null;
        }

        var sourceName = request.PreparedSkeletonSourceName ?? string.Empty;
        var isXen = sourceName.EndsWith(".ske.xen", StringComparison.OrdinalIgnoreCase);
        var isPs3 = sourceName.EndsWith(".ske.ps3", StringComparison.OrdinalIgnoreCase);

        if (domain == XbxMeshSkeletonDomain.ThawXen)
        {
            return request is
                   {
                       PreparedSkeletonIsExactThawXen: true,
                       PreparedSkeletonIsExactLaterXen: false,
                       PreparedSkeletonIsExactLaterPs3: false
                   }
                   && isXen
                ? request.PreparedSkeleton
                : null;
        }

        if (domain == XbxMeshSkeletonDomain.LaterXen)
        {
            return request is
                   {
                       PreparedSkeletonIsExactLaterXen: true,
                       PreparedSkeletonIsExactThawXen: false,
                       PreparedSkeletonIsExactLaterPs3: false
                   }
                   && isXen
                ? request.PreparedSkeleton
                : null;
        }

        if (domain == XbxMeshSkeletonDomain.LaterPs3)
        {
            return request is
                   {
                       PreparedSkeletonIsExactLaterPs3: true,
                       PreparedSkeletonIsExactThawXen: false,
                       PreparedSkeletonIsExactLaterXen: false
                   }
                   && isPs3
                ? request.PreparedSkeleton
                : null;
        }

        if (domain == XbxMeshSkeletonDomain.Psp)
        {
            return request is
                   {
                       PreparedSkeletonIsExactThawXen: false,
                       PreparedSkeletonIsExactLaterXen: false,
                       PreparedSkeletonIsExactLaterPs3: false
                   }
                   && SkeletonAssetLoader.IsExplicitPspMeshSkeletonFileName(sourceName)
                ? request.PreparedSkeleton
                : null;
        }

        return request.PreparedSkeletonIsExactThawXen
               || request.PreparedSkeletonIsExactLaterXen
               || request.PreparedSkeletonIsExactLaterPs3
               || isXen || isPs3
            ? null
            : request.PreparedSkeleton;
    }

    private static Ps2Skeleton? TryLoadExplicitXbxSkeleton(
        string? skeletonPath,
        string meshStem,
        XbxMeshSkeletonDomain domain = XbxMeshSkeletonDomain.Legacy)
    {
        // Skin emission on this route is intentionally caller-explicit. Callers
        // provide an exact file or a directory containing an exact-stem companion.
        // A missing, malformed, or unrelated skeleton preserves historical rigid
        // output. No implicit rig discovery or bone-count inference is permitted.
        // PSP and later skins accept one caller-named file only. A directory
        // would turn the mesh stem into an ownership guess, which both corpora
        // disprove (including PSP containers with several skins and same-sized rigs,
        // and PG's live 104-bone cutscene false companion).
        string? resolvedPath;
        if (domain is XbxMeshSkeletonDomain.Psp
            or XbxMeshSkeletonDomain.LaterXen
            or XbxMeshSkeletonDomain.LaterPs3)
        {
            resolvedPath = !string.IsNullOrWhiteSpace(skeletonPath) && File.Exists(skeletonPath)
                ? skeletonPath
                : null;
        }
        else
        {
            string[] extensions = domain == XbxMeshSkeletonDomain.ThawXen
                ? [".ske.xen"]
                : [".ske.ps2", ".ske.xbx", ".ske.ngc", ".ske"];
            resolvedPath = MeshCompanionResolver.ResolveExplicitPath(
                skeletonPath, meshStem, extensions, ["SKE", "Skeletons"]);
        }
        if (resolvedPath == null)
        {
            return null;
        }

        var fileName = Path.GetFileName(resolvedPath);
        var validName = domain switch
        {
            XbxMeshSkeletonDomain.Psp =>
                SkeletonAssetLoader.IsExplicitPspMeshSkeletonFileName(fileName),
            XbxMeshSkeletonDomain.Legacy =>
                SkeletonAssetLoader.IsExplicitMeshSkeletonFileName(fileName),
            XbxMeshSkeletonDomain.LaterPs3 =>
                SkeletonAssetLoader.IsExplicitLaterPs3MeshSkeletonFileName(fileName),
            _ => SkeletonAssetLoader.IsExplicitThawXenMeshSkeletonFileName(fileName)
        };
        if (!validName)
        {
            return null;
        }

        try
        {
            var bytes = File.ReadAllBytes(resolvedPath);
            if (domain == XbxMeshSkeletonDomain.ThawXen
                && !SkeletonAssetLoader.IsExactThawXenMeshSkeleton(fileName, bytes))
            {
                return null;
            }

            if (domain == XbxMeshSkeletonDomain.LaterXen
                && !SkeletonAssetLoader.IsExactLaterXenMeshSkeleton(fileName, bytes))
            {
                return null;
            }

            if (domain == XbxMeshSkeletonDomain.LaterPs3
                && !SkeletonAssetLoader.IsExactLaterPs3MeshSkeleton(fileName, bytes))
            {
                return null;
            }

            return SkeletonAssetLoader.Parse(fileName, bytes);
        }
        catch
        {
            return null;
        }
    }

    private static ModelDocument ParseRwDff(MeshImportRequest request)
    {
        var clump = RwDffFile.Parse(request.Source.ReadBytes());
        var textureSources = MeshCompanionResolver.BuildRwDffTextureProviders(
            request.Source,
            request.FileName,
            request.TexturePath,
            request.CancellationToken);
        var textureProvider = textureSources.Compatibility;
        var document = ModelDocument.CreateNative(
            request.OutputStem,
            ModelSourceKind.RenderWareDff,
            new RenderWareDffNativeSource(clump, textureProvider)
            {
                SkaAnimations = request.SkaAnimations?.ToArray() ?? [],
                NativeTextures = textureSources.Native,
                NativeTextureUnsupportedReason = textureSources.Reason
            });
        RwGeometryWriter.PopulateRwDff(document, clump, textureProvider);

        if (request.SkaAnimations is { Count: > 0 } rwAnimations && document.Skeletons.Count > 0)
        {
            var skin = clump.Atomics
                .Select(static a => a.SkinData)
                .FirstOrDefault(static s => s != null);
            var boneMap = SkaAnimationWriter.BuildRwDffBoneIndexMap(skin);
            SkaAnimationWriter.PopulateSkaAnimations(
                document, 0, rwAnimations, SkaCompositionMode.Thps3Runtime, boneMap, preserveConstantChannels: true);
        }

        return document;
    }

    private static ModelDocument ParseRwBsp(MeshImportRequest request)
    {
        var world = RwBspFile.Parse(request.Source.ReadBytes());
        var textureProvider = MeshCompanionResolver.BuildRwTxdTextureProvider(
            request.Source, request.FileName, request.TexturePath);

        if (request.Source.FileSystemPath is not { } bspPath
            || !Thps3Ps2LevelManifest.TryResolve(bspPath, out var composition)
            || composition == null)
        {
            return BuildRwBspDocument(request, world, textureProvider);
        }

        RwBspWorld? skyWorld = null;
        MeshNamedTextureResolver? skyTextureProvider = null;
        if (composition.SkyBspPath != null)
        {
            try
            {
                var skySource = new FileSystemAssetSource(composition.SkyBspPath);
                skyWorld = RwBspFile.Parse(skySource.ReadBytes());
                skyTextureProvider = MeshCompanionResolver.BuildRwTxdTextureProvider(
                    skySource, skySource.EntryName);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
                                           or InvalidDataException or ArgumentException or OverflowException)
            {
                // The main BSP remains independently useful. A missing or malformed
                // optional sky must never make that existing standalone route fail.
                return BuildRwBspDocument(request, world, textureProvider);
            }
        }

        var document = ModelDocument.CreateNative(
            request.OutputStem,
            ModelSourceKind.RenderWareBsp,
            new RenderWareBspNativeSource(world, textureProvider));

        if (skyWorld != null)
        {
            var skyMaterialStart = document.Materials.Count;
            AppendRwBspMaterials(document, skyWorld);
            RwBspGeometryWriter.PopulateRwBsp(
                document,
                skyWorld,
                skyTextureProvider,
                skyMaterialStart,
                "sky__",
                new PsxSkyRenderMetadata(LayerIndex: 0),
                "sky__",
                true);
        }

        var levelMaterialStart = document.Materials.Count;
        AppendRwBspMaterials(document, world);
        RwBspGeometryWriter.PopulateRwBsp(
            document,
            world,
            textureProvider,
            levelMaterialStart,
            textureNamePrefix: skyWorld == null ? null : "level__");

        var manifestEntry = composition.ManifestEntry;
        document.NativeMetadata.Add(new Thps3Ps2LevelCompositionMetadata(
            manifestEntry.DisplayName,
            manifestEntry.LoadScriptName,
            manifestEntry.LevelAssetPath,
            manifestEntry.SkyAssetPath,
            manifestEntry.BackgroundColor));
        if (manifestEntry.BackgroundColor is { } backgroundColor)
        {
            document.NativeMetadata.Add(new PsxSkyBackdropMetadata(backgroundColor));
        }

        return document;
    }

    private static ModelDocument BuildRwBspDocument(
        MeshImportRequest request,
        RwBspWorld world,
        MeshNamedTextureResolver? textureProvider)
    {
        var document = ModelDocument.CreateNative(
            request.OutputStem,
            ModelSourceKind.RenderWareBsp,
            new RenderWareBspNativeSource(world, textureProvider));

        AppendRwBspMaterials(document, world);

        RwBspGeometryWriter.PopulateRwBsp(document, world, textureProvider);
        return document;
    }

    private static void AppendRwBspMaterials(ModelDocument document, RwBspWorld world)
    {
        foreach (var material in world.Materials)
        {
            var renderMaterial = new RenderMaterial
            {
                Name = material.TextureName ?? "rw_material"
            };
            renderMaterial.NativeMetadata.Add(new RwGsAlphaRenderMetadata(
                material.GsAlpha,
                material.GsAlphaFix,
                material.IsAdditive,
                material.IsSubtractive,
                material.IsBlend,
                material.TextureName));
            document.Materials.Add(renderMaterial);
        }
    }

    private readonly record struct ModelDocumentAppendSnapshot(
        int SceneCount,
        int[] SceneRootCounts,
        int NodeCount,
        int MeshCount,
        int MaterialCount,
        int TextureCount,
        int SkeletonCount,
        int AnimationCount,
        NativeRenderMetadata[] NativeMetadata,
        int TriangleCount)
    {
        internal static ModelDocumentAppendSnapshot Capture(ModelDocument document)
        {
            return new ModelDocumentAppendSnapshot(
                document.Scenes.Count,
                document.Scenes.Select(static scene => scene.RootNodeIndices.Count).ToArray(),
                document.Nodes.Count,
                document.Meshes.Count,
                document.Materials.Count,
                document.Textures.Count,
                document.Skeletons.Count,
                document.Animations.Count,
                document.NativeMetadata.ToArray(),
                document.TriangleCount);
        }

        internal void Restore(ModelDocument document)
        {
            var existingSceneCount = Math.Min(SceneCount, document.Scenes.Count);
            for (var i = 0; i < existingSceneCount; i++)
            {
                Truncate(document.Scenes[i].RootNodeIndices, SceneRootCounts[i]);
            }

            Truncate(document.Scenes, SceneCount);
            Truncate(document.Nodes, NodeCount);
            Truncate(document.Meshes, MeshCount);
            Truncate(document.Materials, MaterialCount);
            Truncate(document.Textures, TextureCount);
            Truncate(document.Skeletons, SkeletonCount);
            Truncate(document.Animations, AnimationCount);
            document.NativeMetadata.Clear();
            document.NativeMetadata.AddRange(NativeMetadata);
            document.TriangleCount = TriangleCount;
        }

        private static void Truncate<T>(List<T> values, int count)
        {
            if (values.Count > count)
            {
                values.RemoveRange(count, values.Count - count);
            }
        }
    }

    /// <summary>
    ///     Which skeleton family an Xbox-family scene belongs to. At most one route
    ///     resolves exactly, so the first match is the answer.
    /// </summary>
    private static XbxMeshSkeletonDomain ResolveSkeletonDomain(
        PspGeMeshFile? pspMesh, bool isThawXenSkin, bool isLaterXenSkin, bool isLaterPs3Skin)
    {
        if (pspMesh != null)
        {
            return XbxMeshSkeletonDomain.Psp;
        }

        if (isThawXenSkin)
        {
            return XbxMeshSkeletonDomain.ThawXen;
        }

        if (isLaterXenSkin)
        {
            return XbxMeshSkeletonDomain.LaterXen;
        }

        return isLaterPs3Skin ? XbxMeshSkeletonDomain.LaterPs3 : XbxMeshSkeletonDomain.Legacy;
    }

}
