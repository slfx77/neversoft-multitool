namespace NeversoftMultitool.Tests.Core.Formats.Video;

/// <summary>Owns a small flat synthetic-output directory under the repository's ignored TestOutput root.</summary>
internal sealed class VideoConversionTestDirectory : IDisposable
{
    /// <summary>Creates a unique directory without reading private corpora or invoking conversion tools.</summary>
    internal VideoConversionTestDirectory()
    {
        var repository = new DirectoryInfo(AppContext.BaseDirectory);
        while (repository is not null && !File.Exists(System.IO.Path.Combine(repository.FullName, "NeversoftMultitool.slnx")))
        {
            repository = repository.Parent;
        }
        Assert.NotNull(repository);
        Path = System.IO.Path.Combine(repository.FullName, "TestOutput", "video-conversion-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path);
    }

    /// <summary>The exact owned location used for tiny synthetic output sentinels.</summary>
    internal string Path { get; }

    /// <summary>Deletes only files directly inside the owned directory, then requires the directory to be empty.</summary>
    public void Dispose()
    {
        foreach (var file in Directory.EnumerateFiles(Path, "*", SearchOption.TopDirectoryOnly))
        {
            File.Delete(file);
        }
        Directory.Delete(Path, recursive: false);
    }
}
