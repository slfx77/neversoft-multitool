// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.BinaryIO;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;

namespace NeversoftMultitool.Core.Rendering;

/// <summary>Publishes the selected views of one detached THAW PS2 WorldZone, in the usual mesh PNG naming scheme.</summary>
internal static class ThawWorldzonePngCapture
{
    internal static int Write(Ps2WorldzonePreparedScene scene, string directory, string stem,
        IReadOnlyList<string?> protectedInputs, int size, float? azimuth, float elevation, bool objectReview,
        Action<string> onPublished, CancellationToken token, ThawWorldzonePerspective? camera = null,
        bool skyBackground = false, uint gameTimeMilliseconds = 0)
    {
        var views = objectReview ? GlbRenderPresets.ObjectReview : [new RenderView("", azimuth ?? -90, elevation)];
        var missing = 0;
        foreach (var view in views)
        {
            var frame = ThawWorldzoneRasterizer.Render(scene, size, view.Azimuth, view.Elevation, token, camera, skyBackground,
                gameTimeMilliseconds);
            missing = frame.MissingTextureDraws;
            if (missing == scene.Draws.Count)
            {
                throw new InvalidDataException("None of the visible WorldZone draws have a recoverable source texture.");
            }
            var name = view.Name.Length == 0 ? stem : stem + "_" + view.Name;
            var path = Path.Combine(directory, name + ".png");
            TransactionalOutputFile.WriteTransactionally(path, protectedInputs, temporary =>
                ImageWriter.WritePng(temporary, frame.Width, frame.Height, frame.ReadDisplay()), token);
            onPublished(path);
        }
        return missing;
    }
}
