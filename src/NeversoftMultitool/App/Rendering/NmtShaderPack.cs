// SPDX-License-Identifier: 0BSD
#if WINDOWS_GUI
using System.Collections.Frozen;
using System.Security.Cryptography;
using Slfx77.Multitool.WinUI.Direct3D12.Shaders;

namespace NeversoftMultitool.Rendering;

/// <summary>Loads and verifies the app's shader bytecode once per process.</summary>
internal sealed class NmtShaderPack
{
    private const string FileName = "nmt-routes.shaderpack";
    private static readonly NmtShaderPack Application = new(GetApplicationDirectory());

    private readonly string _path;
    private readonly Lazy<FrozenDictionary<(string Variant, string EntryPoint), ReadOnlyMemory<byte>>> _bytecode;

    internal NmtShaderPack(string directory)
    {
        _path = Path.GetFullPath(Path.Combine(directory, FileName));
        _bytecode = new(Load);
    }

    internal static ReadOnlyMemory<byte> GetBytecode(string variant, string entryPoint) =>
        Application.ReadBytecode(variant, entryPoint);

    internal ReadOnlyMemory<byte> ReadBytecode(string variant, string entryPoint)
    {
        try
        {
            if (_bytecode.Value.TryGetValue((variant, entryPoint), out var shader))
            {
                return shader;
            }

            throw new InvalidDataException("The shader entry is missing from the build manifest.");
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            throw new NmtShaderPackException(_path, variant, entryPoint, error);
        }
    }

    private FrozenDictionary<(string Variant, string EntryPoint), ReadOnlyMemory<byte>> Load()
    {
        using var file = File.OpenRead(_path);
        if (file.Length != NmtShaderPackManifest.PackLength)
        {
            throw new InvalidDataException("The shader pack length differs from the one recorded at build time.");
        }

        var hash = SHA256.HashData(file);
        if (!hash.AsSpan().SequenceEqual(Convert.FromHexString(NmtShaderPackManifest.PackSha256)))
        {
            throw new InvalidDataException("The shader pack SHA-256 differs from the one recorded at build time.");
        }

        file.Position = 0;
        var inventory = NmtShaderPackManifest.CreateInventory();
        var pack = ShaderInventoryPack.Read(file, inventory);
        var shaders = new Dictionary<(string, string), ReadOnlyMemory<byte>>(pack.Count);
        foreach (var shader in inventory.Permutations)
        {
            var key = shader.Key;
            if (!pack.TryGetBytecode(key, out var bytecode) ||
                !shaders.TryAdd((key.VariantId, key.EntryPoint), bytecode))
            {
                throw new InvalidDataException($"The build does not resolve a unique shader for '{key.VariantId}/{key.EntryPoint}'.");
            }
        }

        return shaders.ToFrozenDictionary();
    }

    private static string GetApplicationDirectory()
    {
        var processPath = Environment.ProcessPath;
        return processPath is not null &&
            !Path.GetFileNameWithoutExtension(processPath).Equals("dotnet", StringComparison.OrdinalIgnoreCase)
            ? Path.GetDirectoryName(processPath)!
            : AppContext.BaseDirectory;
    }
}

internal sealed class NmtShaderPackException(string packPath, string variant, string entryPoint, Exception cause)
    : InvalidOperationException(
        $"NMT shader pack '{packPath}', nmt-routes/{variant}/{entryPoint}: {cause.Message}", cause)
{
    internal static NmtShaderPackException? Find(Exception? error)
    {
        if (error is AggregateException aggregate)
        {
            foreach (var cause in aggregate.InnerExceptions)
            {
                if (Find(cause) is { } packError)
                {
                    return packError;
                }
            }

            return null;
        }

        return error as NmtShaderPackException ?? (error is null ? null : Find(error.InnerException));
    }
}
#endif
