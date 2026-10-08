namespace NeversoftMultitool.Tests.Core.Formats.Audio;

/// <summary>Owns only one uniquely named temporary directory for small synthetic conversion outputs.</summary>
internal sealed class AudioConversionTestDirectory : IDisposable
{
    private readonly string _temporaryRoot = System.IO.Path.GetFullPath(System.IO.Path.GetTempPath());

    /// <summary>Creates an isolated directory containing no original or private-corpus inputs.</summary>
    public AudioConversionTestDirectory()
    {
        Path = System.IO.Path.Combine(_temporaryRoot, "nmt-audio-operation-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path);
    }

    internal string Path { get; }

    /// <summary>Removes only the verified child directory created by this test instance.</summary>
    public void Dispose()
    {
        var target = System.IO.Path.GetFullPath(Path);
        Assert.Equal(_temporaryRoot.TrimEnd(System.IO.Path.DirectorySeparatorChar), System.IO.Path.GetDirectoryName(target));
        Assert.StartsWith("nmt-audio-operation-", System.IO.Path.GetFileName(target));
        if (Directory.Exists(target))
        {
            Directory.Delete(target, true);
        }
    }
}
