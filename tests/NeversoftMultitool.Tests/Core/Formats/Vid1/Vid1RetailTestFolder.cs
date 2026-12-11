namespace NeversoftMultitool.Tests.Core.Formats.Vid1;

/// <summary>Gives each test a private copy of the retail input for exclusive handle-release checks.</summary>
internal sealed class Vid1RetailTestFolder : IDisposable
{
    private const string DirectoryPrefix = "nmt-vid1-";
    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory(DirectoryPrefix);

    internal string CopyFrom(string sourcePath)
    {
        var path = Path.Combine(_directory.FullName, Path.GetFileName(sourcePath));
        File.Copy(sourcePath, path);
        return path;
    }

    public void Dispose() =>
        TestDirectoryCleanup.Delete(_directory.FullName, Path.GetTempPath(), DirectoryPrefix);
}
