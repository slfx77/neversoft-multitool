// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Formats.Vid1;
using Slfx77.Multitool.Core.Media;
using Slfx77.Multitool.Media.Processes;
using Slfx77.Multitool.Media.Video;

namespace NeversoftMultitool.Core.Formats.Video;

/// <summary>Reads a bounded poster from one exact, caller-leased video source.</summary>
internal static class VideoAssetPoster
{
    private const long MaximumSnapshotBytes = 512L * 1024 * 1024;

    internal static async ValueTask<DecodedImage?> ReadAsync(AssetSource source, int side, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(side);
        side = Math.Min(side, VideoPoster.MaximumDimension);
        var inputs = new List<IAsyncDisposable>(2);
        try
        {
            var cursor = source.OpenRead(token);
            inputs.Add(cursor);
            if (OrdinalFileName.HasExtension(source.EntryName, ".vid"))
            {
                return await Vid1Poster.ReadAsync(cursor, source.EntryName, side, side, token).ConfigureAwait(false);
            }
            if (OrdinalFileName.HasExtension(source.EntryName, ".str"))
            {
                await using var posterSource = new StrPosterSource(cursor, token);
                return await VideoPoster.ReadDefaultAsync(posterSource, side, side, token).ConfigureAwait(false);
            }

            if (SfdConverter.FindFfmpeg(token) is not { } ffmpeg || SfdConverter.FindFfprobe(token) is not { } ffprobe ||
                !cursor.CanSeek || cursor.Length > MaximumSnapshotBytes)
            {
                return null;
            }

            var snapshot = await MediaProcessInputFile.CreateAsync(cursor, MaximumSnapshotBytes, token)
                .ConfigureAwait(false);
            inputs.Add(snapshot);
            await using (var probe = File.OpenRead(snapshot.Path))
            {
                if (!await FfmpegVideoFormats.IsPosterInputAsync(probe, source.EntryName, token).ConfigureAwait(false))
                {
                    return null;
                }
            }

            return await FfmpegVideoPoster.ReadAsync(Path.GetFullPath(ffmpeg), Path.GetFullPath(ffprobe),
                snapshot, side, side, token).ConfigureAwait(false);
        }
        catch (Exception failure)
        {
            var retained = inputs.AsEnumerable().Reverse().ToArray();
            inputs.Clear();
            AssetInputRetirement.RetireFailedAdmission(failure, retained, nameof(VideoAssetPoster));
            throw;
        }
        finally
        {
            if (inputs.Count > 0)
            {
                var owner = new MediaInputOwner(inputs.AsEnumerable().Reverse().ToArray());
                try
                {
                    await owner.DisposeAsync().ConfigureAwait(false);
                }
                catch (Exception failure)
                {
                    failure.Data[StreamingMediaProcess.RetirementDataKey] = owner;
                    throw;
                }
            }
        }
    }
}
