namespace NeversoftMultitool.Tests.Core.Formats.Video;

/// <summary>Owns one uniquely named staging scope, including only synthetic files created by its test.</summary>
internal sealed class VideoStagingTestScope : IDisposable
{
    /// <summary>Chooses a fresh scope without creating a directory before production staging admission.</summary>
    internal VideoStagingTestScope()
    {
        Name = "VideoStreamTest-" + Guid.NewGuid().ToString("N");
        DirectoryPath = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "NeversoftMultitool", Name));
    }

    /// <summary>The single path component passed to the production staging API.</summary>
    internal string Name { get; }

    /// <summary>The exact scope in which the production API may create random stage directories.</summary>
    internal string DirectoryPath { get; }

    /// <summary>Deletes only this test's exact scope after all temporary owners have been released.</summary>
    public void Dispose()
    {
        var expected = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "NeversoftMultitool", Name));
        Assert.Equal(expected, DirectoryPath);
        if (Directory.Exists(DirectoryPath))
        {
            Directory.Delete(DirectoryPath, recursive: true);
        }
    }
}
