using System.Text.Json.Serialization;
using NeversoftMultitool.Core.Formats.Mesh.N64;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Original game render metadata fields shared by the GLB extras and Blender package writers.</summary>
internal static class NativeRenderMetadataJson
{
    internal static Dictionary<string, object?> ToDictionary(NativeRenderMetadata metadata)
    {
        var result = new Dictionary<string, object?>
        {
            ["kind"] = metadata.Kind
        };

        switch (metadata)
        {
            case P8SkaterMetadata project8:
                result["id"] = project8.Id;
                result["idleName"] = project8.IdleName;
                result["idleDurationSeconds"] = project8.IdleDurationSeconds;
                break;
            case ThawXenSkaterMetadata thaw:
                result["id"] = thaw.Id;
                result["idleName"] = thaw.IdleName;
                result["idleDurationSeconds"] = thaw.IdleDurationSeconds;
                break;
            case Thug2XbxSkaterMetadata thug2:
                result["id"] = thug2.Id;
                result["idleName"] = thug2.IdleName;
                result["idleDurationSeconds"] = thug2.IdleDurationSeconds;
                break;
            case Thps4PcSkaterMetadata skater:
                result["id"] = skater.Id;
                result["body"] = skater.BodyName;
                result["board"] = skater.BoardName;
                if (skater.Clothing != null)
                {
                    foreach (var (slot, fileName) in skater.Clothing)
                        result[slot] = fileName;
                }
                result["skeleton"] = skater.SkeletonName;
                result["defaultPose"] = skater.DefaultPoseName;
                result["idleName"] = skater.IdleName;
                result["idleSource"] = skater.IdleSourceName;
                result["idleDurationSeconds"] = skater.IdleDurationSeconds;
                result["flipped"] = skater.Flipped;
                if (skater.DeckImageName is { } deck)
                {
                    result["deckImage"] = deck;
                    result["deckTextureChecksum"] = skater.DeckTextureChecksum;
                }
                if (skater.GriptapeImageName is { } griptape)
                {
                    result["griptapeImage"] = griptape;
                    result["griptapeTextureChecksum"] = skater.GriptapeTextureChecksum;
                }
                if (skater.Artwork is { Count: > 0 } swaps)
                    result["artwork"] = swaps.Select(swap => new Dictionary<string, object?>
                    {
                        ["slot"] = swap.Slot, ["replace"] = swap.ReplaceTexture,
                        ["image"] = swap.Image, ["textureChecksum"] = swap.TextureChecksum
                    }).ToList();
                break;
            case GbaDhjCourseMaterialMetadata course:
                result["courseIndex"] = course.Course;
                result[course.Flat ? "paletteIndex" : "texturePage"] = course.Index;
                result["romDataOffset"] = course.DataOffset;
                if (course.PaletteWord is { } word) result["paletteBgr555"] = word;
                result["faceMaterialWords"] = course.MaterialWords;
                break;
            case Ps2GsRenderMetadata ps2:
                result["alpha"] = ps2.Alpha;
                result["test"] = ps2.Test;
                result["frame"] = ps2.Frame;
                result["tex0"] = ps2.Tex0;
                result["tex1"] = ps2.Tex1;
                result["texa"] = ps2.Texa;
                result["clamp"] = ps2.Clamp;
                result["textureChecksum"] = ps2.TextureChecksum;
                result["groupChecksum"] = ps2.GroupChecksum;
                result["alphaRef"] = ps2.AlphaRef;
                result["source"] = ps2.Source;
                break;
            case DdmBlendRenderMetadata ddm:
                result["blendMode"] = ddm.BlendMode;
                result["drawOrder"] = ddm.DrawOrder; // Legacy key: companion index, never draw priority.
                result["flags"] = ddm.Flags;
                result["psxTextureIndex"] = ddm.PsxTextureIndex;
                result["psxTextureFlags"] = ddm.PsxTextureFlags;
                result["sourceAlphaBits"] = ddm.SourceAlphaBits;
                result["sourceAlphaMode"] = ddm.SourceAlphaMode.ToString();
                result["portableApproximation"] = ddm.PortableApproximation;
                result["detailIndex"] = ddm.TextureState?.DetailIndex;
                result["textureDeclarationUnresolved"] = ddm.TextureDeclarationUnresolved;
                result["detailName"] = ddm.TextureState?.DetailName;
                result["detailUvScale"] = ddm.TextureState?.DetailUvScale;
                result["detailDdsResolved"] = ddm.TextureState?.DetailDds is { Length: > 0 };
                result["clampU"] = ddm.TextureState?.ClampU;
                result["clampV"] = ddm.TextureState?.ClampV;
                result["linearMipFilter"] = ddm.TextureState?.LinearMipFilter;
                result["sourcePolygonOffsetFactor"] = ddm.TextureState?.PolygonOffsetFactor;
                result["sourcePolygonOffsetUnits"] = ddm.TextureState?.PolygonOffsetUnits;
                result["sourceSphereCenter"] = new[] { ddm.SourceSphereCenter.X, ddm.SourceSphereCenter.Y, ddm.SourceSphereCenter.Z };
                result["sourceSphereRadius"] = ddm.SourceSphereRadius;
                result["textureName"] = ddm.TextureName;
                result["diffuseR"] = ddm.DiffuseR;
                result["diffuseG"] = ddm.DiffuseG;
                result["diffuseB"] = ddm.DiffuseB;
                result["diffuseA"] = ddm.DiffuseA;
                break;
            case RwGsAlphaRenderMetadata rw:
                result["gsAlpha"] = rw.GsAlpha;
                result["gsAlphaFix"] = rw.GsAlphaFix;
                result["isAdditive"] = rw.IsAdditive;
                result["isSubtractive"] = rw.IsSubtractive;
                result["isBlend"] = rw.IsBlend;
                result["textureName"] = rw.TextureName;
                if (rw.HasSkaterColorOverride) result["skaterColorOverride"] = true;
                break;
            case PspGeMaterialRenderMetadata psp:
                result["checksum"] = psp.Checksum;
                result["textureChecksum"] = psp.TextureChecksum;
                result["baseTextureDecoded"] = psp.BaseTextureDecoded;
                result["baseTextureBound"] = psp.BaseTextureBound;
                result["bindingStatus"] = psp.BindingStatus;
                result["portableAppearance"] = psp.PortableAppearance;
                result["rgbDoublingUnapplied"] = psp.RgbDoublingUnapplied;
                result["lightingUnapplied"] = psp.LightingUnapplied;
                result["generatedCoordinatesUnapplied"] = psp.GeneratedCoordinatesUnapplied;
                result["textureFunctionUnapplied"] = psp.TextureFunctionUnapplied;
                result["blendUnapplied"] = psp.BlendUnapplied;
                result["alphaTestUnapplied"] = psp.AlphaTestUnapplied;
                result["samplerUnapplied"] = psp.SamplerUnapplied;
                result["nativeMipChainUnapplied"] = psp.NativeMipChainUnapplied;
                result["cullUnapplied"] = psp.CullUnapplied;
                result["cullEnable"] = psp.State.CullEnable;
                result["lightingEnable"] = psp.State.LightingEnable;
                result["materialSpecularColor"] = psp.State.MaterialSpecularColor;
                result["materialSpecularExponentRaw"] = psp.State.MaterialSpecularExponentRaw;
                result["cullMode"] = psp.State.CullMode;
                result["textureEnable"] = psp.State.TextureEnable;
                result["alphaBlendEnable"] = psp.State.AlphaBlendEnable;
                result["alphaTestEnable"] = psp.State.AlphaTestEnable;
                result["textureFunction"] = psp.State.TextureFunction;
                result["textureFilter"] = psp.State.TextureFilter;
                result["textureLevel"] = psp.State.TextureLevel;
                result["textureWrap"] = psp.State.TextureWrap;
                result["textureMode"] = psp.State.TextureMode;
                result["mapMode"] = psp.State.MapMode;
                result["mapLights"] = psp.State.MapLights;
                result["alphaTest"] = psp.State.AlphaTest;
                result["blend"] = psp.State.Blend;
                result["blendFixA"] = psp.State.BlendFixA;
                result["blendFixB"] = psp.State.BlendFixB;
                break;
            case P8Ps3ParkMaterialRenderMetadata park:
                return park.ToDictionary();
            case NextGenSkinAlphaMetadata skinAlpha:
                return skinAlpha.ToDictionary();
            case ProvingGroundXenBlendCoverage pgXen:
                return pgXen.ToDictionary();
            case ProvingGroundXenWibble wibble:
                return wibble.ToDictionary();
            case NgcWiiCoverageRenderMetadata coverage:
                return coverage.ToDictionary();
            case NgcWiiOverlayRenderMetadata overlay:
                return overlay.ToDictionary();
            case NgcWiiFourLayerRenderMetadata fourLayer:
                return fourLayer.ToDictionary();
            case NgcWiiIndirectInputsMetadata indirect:
                return indirect.ToDictionary();
            case DhjWiiStartupLightMetadata startupLight:
                return startupLight.ToDictionary();
            case ThawXenV3MaterialRenderMetadata thawXen:
                result["checksum"] = thawXen.Checksum;
                result["version"] = thawXen.Version;
                result["headerSize"] = thawXen.HeaderSize;
                result["rawNameLikeWord"] = thawXen.RawNameLikeWord;
                result["rawHeaderWord"] = thawXen.RawHeaderWord;
                result["rawAlphaWord"] = thawXen.RawAlphaWord;
                result["rawWord2C"] = thawXen.RawWord2C;
                result["doubleSidedByte"] = thawXen.DoubleSidedByte;
                result["rawCutoffByte"] = thawXen.RawCutoffByte;
                result["cutoffEnabled"] = thawXen.CutoffEnabled;
                result["sourcePassCount"] = thawXen.SourcePassCount;
                result["projectedPassCount"] = thawXen.ProjectedPassCount;
                result["auxiliaryPassCount"] = thawXen.AuxiliaryPassCount;
                result["passes"] = thawXen.Passes.Select(static pass =>
                    new Dictionary<string, object?>
                    {
                        ["sourceIndex"] = pass.SourceIndex,
                        ["role"] = pass.Role,
                        ["rawFlags"] = pass.RawFlags,
                        ["textureChecksum"] = pass.TextureChecksum,
                        ["colorRawBits"] = new[]
                        {
                            pass.ColorXBits, pass.ColorYBits, pass.ColorZBits, pass.ColorWBits
                        },
                        ["rawBlendWord"] = pass.RawBlendWord,
                        ["rawAddressingWord"] = pass.RawAddressingWord,
                        ["projected"] = pass.Projected
                    }).ToList();
                break;
            case XbxMaterialRenderMetadata xbx:
                result["checksum"] = xbx.Checksum;
                result["nameChecksum"] = xbx.NameChecksum;
                result["alphaCutoff"] = xbx.AlphaCutoff;
                result["sorted"] = xbx.Sorted;
                result["drawOrder"] = xbx.DrawOrder;
                result["zBias"] = xbx.ZBias;
                result["firstTextureChecksum"] = xbx.FirstTextureChecksum;
                result["pass0BlendMode"] = xbx.Pass0BlendMode;
                result["pass0FixedAlpha"] = xbx.Pass0FixedAlpha;
                result["passCount"] = xbx.PassCount;
                if (xbx.BakedRecipe != null)
                {
                    result["bakedRecipe"] = xbx.BakedRecipe;
                }

                break;
            case CollisionRenderMetadata collision:
                result["objectCount"] = collision.ObjectCount;
                break;
            case HavokCylinderMetadata cylinder:
                var shape = cylinder.Shape;
                result["start"] = new[] { shape.Start.X, shape.Start.Y, shape.Start.Z };
                result["end"] = new[] { shape.End.X, shape.End.Y, shape.End.Z };
                result["radialU"] = new[] { shape.RadialU.X, shape.RadialU.Y, shape.RadialU.Z };
                result["radialV"] = new[] { shape.RadialV.X, shape.RadialV.Y, shape.RadialV.Z };
                result["radius"] = shape.Radius;
                result["convexMargin"] = shape.ConvexMargin;
                break;
            case HavokSphereMetadata sphere:
                var center = sphere.Shape.Center;
                result["center"] = new[] { center.X, center.Y, center.Z };
                result["radius"] = sphere.Shape.Radius;
                break;
            case HavokCapsuleMetadata capsule:
                var capsuleShape = capsule.Shape;
                result["start"] = new[] { capsuleShape.Start.X, capsuleShape.Start.Y, capsuleShape.Start.Z };
                result["end"] = new[] { capsuleShape.End.X, capsuleShape.End.Y, capsuleShape.End.Z };
                result["radius"] = capsuleShape.Radius;
                break;
            case CollisionOverlayRenderMetadata collisionOverlay:
                result["companionName"] = collisionOverlay.CompanionName;
                result["objectCount"] = collisionOverlay.ObjectCount;
                result["triangleCount"] = collisionOverlay.TriangleCount;
                if (collisionOverlay.HavokSpheres.Count > 0)
                {
                    result["havokSpheres"] = collisionOverlay.HavokSpheres
                        .Select(static sourceSphere => ToDictionary(new HavokSphereMetadata(sourceSphere))).ToArray();
                    result["havokSphereScale"] = collisionOverlay.HavokShapeScale;
                }
                if (collisionOverlay.HavokCapsules.Count > 0)
                {
                    result["havokCapsules"] = collisionOverlay.HavokCapsules
                        .Select(static sourceCapsule => ToDictionary(new HavokCapsuleMetadata(sourceCapsule))).ToArray();
                    result["havokCapsuleScale"] = collisionOverlay.HavokShapeScale;
                }
                break;
            case Thps4Ps2CollisionOverlayMetadata thps4Collision:
                result["structureName"] = thps4Collision.StructureName;
                result["ownerName"] = thps4Collision.OwnerName;
                result["companionName"] = thps4Collision.CompanionName;
                result["isDictionary"] = thps4Collision.IsDictionary;
                result["matchedRenderObjects"] = thps4Collision.MatchedRenderObjects;
                break;
            case RwBspCollisionFlagsRenderMetadata rwBspCollisionFlags:
                result["collisionFlags"] = rwBspCollisionFlags.CollisionFlags;
                break;
            case PsxCollisionFlagsRenderMetadata psxCollisionFlags:
                result["collisionFlags"] = psxCollisionFlags.CollisionFlags;
                result["loaderInvisible"] = psxCollisionFlags.LoaderInvisible;
                result["collisionDialect"] = PsxCollisionClassifier.Name(psxCollisionFlags.Dialect);
                result["collisionClass"] = PsxCollisionClassifier.Name(psxCollisionFlags.Class);
                result["collisionColor"] = PsxCollisionClassifier.ColourHex(psxCollisionFlags.Class);
                break;
            case N64CollisionTriggerRenderMetadata n64CollisionTrigger:
                result["rawFlags"] = n64CollisionTrigger.RawFlags;
                result["collisionTriggerFlags"] = n64CollisionTrigger.CollisionTriggerFlags;
                result["renderFlags"] = n64CollisionTrigger.FaceFlags;
                result["loaderInvisible"] = n64CollisionTrigger.LoaderInvisible;
                break;
            case NgcCollisionRenderMetadata ngcCollision:
                result["companionName"] = ngcCollision.CompanionName;
                result["positionPoolKind"] = ngcCollision.PositionPoolKind;
                result["objectCount"] = ngcCollision.ObjectCount;
                result["triangleCount"] = ngcCollision.TriangleCount;
                break;
            case Thps3Ps2LevelCompositionMetadata rwLevel:
                result["displayName"] = rwLevel.DisplayName;
                result["loadScriptName"] = rwLevel.LoadScriptName;
                result["levelAssetPath"] = rwLevel.LevelAssetPath;
                result["skyAssetPath"] = rwLevel.SkyAssetPath;
                result["backgroundColor"] = rwLevel.BackgroundColor;
                if (rwLevel.NodeArrayAssetPath is { } nodes)
                {
                    result["nodeArrayAssetPath"] = nodes;
                }
                if (rwLevel.PlayerOneRestart is { } restart)
                {
                    result["playerOneRestart"] = new Dictionary<string, object?>
                    {
                        ["name"] = restart.Name,
                        ["nameChecksum"] = restart.NameChecksum,
                        ["position"] = new[] { restart.Position.X, restart.Position.Y, restart.Position.Z },
                        ["anglesRadians"] = new[] { restart.AnglesRadians.X, restart.AnglesRadians.Y, restart.AnglesRadians.Z }
                    };
                }
                if (rwLevel.ClipDistances is { } clips)
                {
                    result["nearClipDistance"] = clips.Near;
                    result["farClipDistance"] = clips.Far;
                }
                break;
            case PspLevelCompositionMetadata pspLevel:
                result["game"] = pspLevel.Game;
                result["structureName"] = pspLevel.StructureName;
                result["levelSceneName"] = pspLevel.LevelSceneName;
                result["skySceneName"] = pspLevel.SkySceneName;
                result["outerShellSceneName"] = pspLevel.OuterShellSceneName;
                result["isNetworkVariant"] = pspLevel.IsNetworkVariant;
                break;
            case Ps2WorldzoneRenderMetadata worldzone:
                result["sourceName"] = worldzone.SourceName;
                result["mdlCount"] = worldzone.MdlCount;
                result["timeOfDay"] = worldzone.TimeOfDay;
                result["coordinateScale"] = worldzone.CoordinateScale;
                break;
            case Ps2WorldzoneLeafRenderMetadata worldzoneLeaf:
                result["mdlName"] = worldzoneLeaf.MdlName;
                result["leafIndex"] = worldzoneLeaf.LeafIndex;
                result["space"] = worldzoneLeaf.Space;
                result["renderLayer"] = worldzoneLeaf.RenderLayer;
                result["renderOrder"] = worldzoneLeaf.RenderOrder;
                result["isBillboard"] = worldzoneLeaf.IsBillboard;
                result["isLocalSpace"] = worldzoneLeaf.IsLocalSpace;
                result["nodeColour"] = worldzoneLeaf.NodeColour;
                result["nodeFlags"] = worldzoneLeaf.NodeFlags;
                result["drawIndex"] = worldzoneLeaf.DrawIndex;
                result["passIndex"] = worldzoneLeaf.PassIndex;
                result["overlapGroup"] = worldzoneLeaf.OverlapGroup;
                result["blendOffset"] = new[]
                {
                    worldzoneLeaf.BlendOffsetX, worldzoneLeaf.BlendOffsetY, worldzoneLeaf.BlendOffsetZ
                };
                break;
            case MeshDrawOrderMetadata drawOrder:
                result["drawIndex"] = drawOrder.DrawIndex;
                result["passIndex"] = drawOrder.PassIndex;
                result["overlapGroup"] = drawOrder.OverlapGroup;
                result["blendOffset"] = new[]
                {
                    drawOrder.BlendOffsetX, drawOrder.BlendOffsetY, drawOrder.BlendOffsetZ
                };
                break;
            case PsxSkyBackdropMetadata backdrop:
                // The engine's framebuffer clear colour (TRG SetSkyColor),
                // recorded at document scope; a region can name one while
                // owning no sky mesh. R<<16 | G<<8 | B.
                result["skyColor"] = backdrop.SkyColor;
                break;
            case PsxParkOrderingFace orderingFace:
                result["corners"] = orderingFace.Corners;
                result["bias"] = orderingFace.Bias;
                result["objectIndex"] = orderingFace.ObjectIndex;
                result["faceIndex"] = orderingFace.FaceIndex;
                break;
            case PsxSemiTransparentLiftMetadata semiLift:
                // Informational round-trip record of the already-BAKED vertex
                // lift. Deliberately not "blendOffset" — the importer would
                // re-apply that key at object level and double the lift.
                result["steps"] = semiLift.Steps;
                result["bakedLiftDirection"] = new[]
                {
                    semiLift.DirectionX, semiLift.DirectionY, semiLift.DirectionZ
                };
                break;
            case Ps2WorldzoneBillboardMetadata billboard:
                result["billboardKind"] = billboard.BillboardKind;
                result["anchor"] = new[] { billboard.AnchorX, billboard.AnchorY, billboard.AnchorZ };
                result["size"] = new[] { billboard.Width, billboard.Height };
                result["pivot"] = new[] { billboard.PivotX, billboard.PivotY, billboard.PivotZ };
                result["axis"] = new[] { billboard.AxisX, billboard.AxisY, billboard.AxisZ };
                break;
            case PsxAxialBillboardMetadata axialBillboard:
                // PSX sprite-vertex quad: mesh-local glTF units; the importer
                // attaches a Locked Track constraint about the axis.
                result["anchor"] = new[]
                {
                    axialBillboard.AnchorX, axialBillboard.AnchorY, axialBillboard.AnchorZ
                };
                result["axis"] = new[]
                {
                    axialBillboard.AxisX, axialBillboard.AxisY, axialBillboard.AxisZ
                };
                break;
            case ProvingGroundBellBillboardMetadata bellBillboard:
                result["pivot"] = new[] { bellBillboard.Pivot.X, bellBillboard.Pivot.Y, bellBillboard.Pivot.Z };
                break;
        }

        return result;
    }
}

// Boxed values require generated contracts even when their declared type is object.
[JsonSourceGenerationOptions(
    WriteIndented = true,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    GenerationMode = JsonSourceGenerationMode.Metadata)]
[JsonSerializable(typeof(Dictionary<string, object?>), TypeInfoPropertyName = "NativeMetadata")]
[JsonSerializable(typeof(Dictionary<string, object?>[]), TypeInfoPropertyName = "NativeMetadataArray")]
[JsonSerializable(typeof(List<Dictionary<string, object?>>))]
[JsonSerializable(typeof(string))]
[JsonSerializable(typeof(string[]))]
[JsonSerializable(typeof(bool))]
[JsonSerializable(typeof(byte))]
[JsonSerializable(typeof(ushort))]
[JsonSerializable(typeof(int))]
[JsonSerializable(typeof(uint))]
[JsonSerializable(typeof(ulong))]
[JsonSerializable(typeof(float))]
[JsonSerializable(typeof(float[]))]
[JsonSerializable(typeof(uint[]))]
internal sealed partial class NativeRenderMetadataJsonContext : JsonSerializerContext;
