// SPDX-License-Identifier: 0BSD
using System.Numerics;
using NeversoftMultitool.Core.Formats.Gba;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;

namespace NeversoftMultitool.Core.Formats.Mobile;

/// <summary>Builds the common model document from original Zodiac geometry, pose and appearance inputs.</summary>
internal static class ZodiacModelDocument
{
    internal static ModelDocument Build(GbaThps4RiderModel.ModelInfo model, int? clip, float ticksPerSecond = 60,
        GbaRiderPage? page = null, int outfitIndex = 0, int boardIndex = 0, CancellationToken token = default,
        ZodiacRiderNativeSource? rider = null, int? baseFrame = null)
    {
        var document = rider is null
            ? new ModelDocument { Name = $"zodiac_model_{model.Index:D2}" }
            : ModelDocument.CreateNative(ZodiacRiderNativeSource.DocumentName(rider.OutfitIndex), rider.Kind, rider);
        var appearance = model.Index == 0 ? ZodiacRiderAppearance.TryCreate(model.Data, outfitIndex, boardIndex) : null;
        var selectedFaces = appearance?.ReadSelectedFaces(model).Select(row => row.Face).ToArray();
        var sourcePose = ZodiacModelPose.TryCreate(model.Data, token)
            ?.WithAlternatePart(appearance?.SelectedOutfit.AlternatePart);
        if (rider is not null && (appearance is null || sourcePose is null))
        {
            throw new InvalidDataException("The Zodiac rider model does not match the retail pose and outfit data.");
        }

        Func<int, Vector3[]>? poseReader = sourcePose is null ? null : frame => sourcePose.ReadGlbFrame(frame, token);
        if (clip.HasValue)
        {
            if (!GbaThps4RiderAnimatedWriter.TryPopulate(document, model, clip.Value, page, ticksPerSecond, poseReader,
                    selectedFaces, preserveTickHolds: rider is not null))
            {
                throw new InvalidDataException($"Cannot export model {model.Index}, clip {clip.Value}");
            }
        }
        else
        {
            var basePose = baseFrame is { } frame
                ? poseReader?.Invoke(frame) ?? throw new InvalidDataException("The original Zodiac rider pose is unavailable.")
                : null;
            GbaThps4RiderGeometryWriter.Populate(document, model, page, poseReader: poseReader,
                selectedFaces: selectedFaces, basePose: basePose);
        }

        return document;
    }
}
