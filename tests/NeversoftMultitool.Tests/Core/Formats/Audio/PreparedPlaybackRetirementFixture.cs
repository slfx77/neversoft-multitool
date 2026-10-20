// SPDX-License-Identifier: 0BSD
using Slfx77.Multitool.Core.Playback;

namespace NeversoftMultitool.Tests.Core.Formats.Audio;

/// <summary>Provides real failed returned-storage cleanup behind an explicitly declared preparation marker.</summary>
/// <remarks>This adapter fixture does not inject a failure inside Shared creation. Its own known child blocks
/// nonrecursive directory removal; cleanup deletes only that child before retrying the exact storage owner.</remarks>
internal sealed class PreparedPlaybackRetirementFixture : IAsyncDisposable
{
    private readonly PreparedMediaFile _file;

    /// <summary>Retains the exact returned storage and its independently observed nonrecursive cleanup failure.</summary>
    /// <param name="file">The real storage whose private directory remains blocked.</param>
    /// <param name="child">Only this fixture's own child path inside that exact directory.</param>
    /// <param name="failure">The original first directory-cleanup failure.</param>
    private PreparedPlaybackRetirementFixture(PreparedMediaFile file, string child, IOException failure)
    {
        _file = file;
        ChildPath = child;
        Failure = failure;
    }

    /// <summary>The exact private directory whose cleanup is blocked by this fixture's child.</summary>
    internal string DirectoryPath => Path.GetDirectoryName(_file.FilePath)!;
    /// <summary>The known test-owned child; no parent enumeration or recursive deletion is used.</summary>
    internal string ChildPath { get; }
    /// <summary>The exact actual directory-cleanup error retained as independent diagnostics.</summary>
    internal IOException Failure { get; }

    /// <summary>Stages actual bytes, adds a known child, then observes the first nonrecursive cleanup refusal.</summary>
    /// <param name="token">Cancels ordinary staging and the fixture's own child write.</param>
    /// <returns>The exact failed-storage owner and child blocker, with creation already completed.</returns>
    internal static async Task<PreparedPlaybackRetirementFixture> CreateAsync(CancellationToken token)
    {
        byte[] bytes = [7, 8, 9];
        var file = await PreparedMediaFile.CreateAsync(bytes, ".bin", token);
        var child = Path.Combine(Path.GetDirectoryName(file.FilePath)!, "test-owned-unexpected-child");
        try
        {
            await File.WriteAllTextAsync(child, "owned fixture child", token);
            try
            {
                await file.DisposeAsync();
            }
            catch (IOException failure)
            {
                return new PreparedPlaybackRetirementFixture(file, child, failure);
            }
            throw new InvalidOperationException("The fixture child must prevent nonrecursive storage removal.");
        }
        catch
        {
            if (File.Exists(child))
            {
                File.Delete(child);
            }
            await file.DisposeAsync();
            throw;
        }
    }

    /// <summary>Declares the exact real failed owner on an independently controlled original source failure.</summary>
    /// <param name="failure">The exact source error receiving declared owner and cleanup-diagnostic markers.</param>
    internal void Attach(Exception failure)
    {
        failure.Data[PreparedMediaFile.RetirementDataKey] = _file;
        failure.Data[PreparedMediaFile.CleanupFailureDataKey] = Failure;
    }

    /// <summary>Removes only this fixture's known child, leaving actual storage retirement to the ordered owner.</summary>
    internal void Unblock()
    {
        if (File.Exists(ChildPath))
        {
            File.Delete(ChildPath);
        }
    }

    /// <summary>Starts one fresh explicit retirement attempt and exposes its single Task to the exception recorder.</summary>
    /// <param name="owner">The existing ordered owner; no ownership, retry policy or disposal order is changed.</param>
    /// <returns>The Task for this one DisposeAsync call; synchronous failures still escape inside the recorder callback.</returns>
    internal static Task RetireOnceAsync(IAsyncDisposable owner) => owner.DisposeAsync().AsTask();

    /// <summary>Retires only the known test child and exact prepared storage, including assertion-failure cleanup.</summary>
    /// <returns>Completion after removing only the known child and retiring the exact stored owner.</returns>
    public async ValueTask DisposeAsync()
    {
        Unblock();
        await _file.DisposeAsync();
    }
}
