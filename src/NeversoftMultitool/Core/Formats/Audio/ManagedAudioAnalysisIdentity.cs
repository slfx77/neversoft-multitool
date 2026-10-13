using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics.Arm;
using System.Runtime.Intrinsics.X86;
using System.Security.Cryptography;
using System.Text;
using Slfx77.Multitool.Core.Caching;
using Slfx77.Multitool.Media.Playback;

namespace NeversoftMultitool.Core.Formats.Audio;

/// <summary>Identifies admitted application audio code and runtime without inspecting or advancing its input.</summary>
/// <remarks>Shared separately identifies prepared content, occurrence, selected track, timeline and envelope options.
/// Recipes describe actual PCM interpretation; module identities invalidate kernel and adapter changes automatically.</remarks>
internal static class ManagedAudioAnalysisIdentity
{
    private const int MaximumTextBytes = 4096;
    private static readonly UTF8Encoding IdentityEncoding = new(false, true);

    /// <summary>Combines a bounded audio recipe with managed implementation, runtime and optional external evidence.</summary>
    /// <param name="recipe">Invariant revision and interpretation of the actual admitted audio path.</param>
    /// <param name="externalIdentity">Complete external decoder evidence, or empty for a self-contained managed kernel.</param>
    /// <returns>A copied immutable key without source paths, localized text or transient cursor state.</returns>
    /// <exception cref="ArgumentException">The recipe is blank or an input exceeds its identity bound.</exception>
    /// <exception cref="NotSupportedException">The runtime cannot supply complete bounded implementation metadata.</exception>
    internal static AudioWaveformCacheKey Create(string recipe, ReadOnlySpan<byte> externalIdentity = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(recipe);
        if (IdentityEncoding.GetByteCount(recipe) > MaximumTextBytes)
        {
            throw new ArgumentException("The audio identity recipe exceeds its UTF-8 bound.", nameof(recipe));
        }
        if (externalIdentity.Length > AudioWaveformCacheKey.MaximumIdentityBytes)
        {
            throw new ArgumentException("External audio identity exceeds its byte bound.", nameof(externalIdentity));
        }

        using var bytes = new MemoryStream();
        using var writer = new BinaryWriter(bytes, IdentityEncoding, true);
        writer.Write("Neversoft.ManagedAudioAnalysis.v1");
        writer.Write(recipe);
        WriteModule(writer, typeof(ManagedAudioAnalysisIdentity));
        WriteModule(writer, typeof(AudioWaveformCacheKey));
        WriteModule(writer, typeof(DecodedMediaAudioSource));
        WriteRuntimeText(writer, RuntimeInformation.FrameworkDescription);
        WriteRuntimeText(writer, Environment.Version.ToString());
        WriteRuntimeText(writer, RuntimeInformation.OSDescription);
        WriteRuntimeText(writer, RuntimeInformation.OSArchitecture.ToString());
        WriteRuntimeText(writer, RuntimeInformation.ProcessArchitecture.ToString());
        writer.Write(BitConverter.IsLittleEndian);
        writer.Write(RuntimeFeature.IsDynamicCodeSupported);
        writer.Write(RuntimeFeature.IsDynamicCodeCompiled);
        writer.Write(Vector.IsHardwareAccelerated);
        writer.Write(Vector<float>.Count);
        writer.Write(Sse2.IsSupported);
        writer.Write(Fma.IsSupported);
        writer.Write(AdvSimd.IsSupported);
        writer.Write(AdvSimd.Arm64.IsSupported);
        writer.Write(externalIdentity.Length);
        if (!externalIdentity.IsEmpty)
        {
            writer.Write(SHA256.HashData(externalIdentity));
        }
        writer.Flush();
        return new AudioWaveformCacheKey(bytes.GetBuffer().AsSpan(0, checked((int)bytes.Length)));
    }

    /// <summary>Writes the loaded module revision without locating or opening an assembly file.</summary>
    /// <param name="writer">The private canonical identity writer.</param>
    /// <param name="implementation">A concrete type in the implementation module being identified.</param>
    /// <exception cref="NotSupportedException">The loaded module has no usable build identity.</exception>
    private static void WriteModule(BinaryWriter writer, Type implementation)
    {
        var revision = implementation.Module.ModuleVersionId;
        if (revision == Guid.Empty)
        {
            throw new NotSupportedException("The audio implementation has no module identity.");
        }
        writer.Write(revision.ToByteArray());
    }

    /// <summary>Bounds runtime metadata before writing its unambiguous UTF-8 length prefix.</summary>
    /// <param name="writer">The private canonical identity writer.</param>
    /// <param name="value">Nonempty metadata reported by the current runtime.</param>
    /// <exception cref="NotSupportedException">Runtime metadata is missing or exceeds its supported bound.</exception>
    private static void WriteRuntimeText(BinaryWriter writer, string value)
    {
        if (string.IsNullOrWhiteSpace(value) || IdentityEncoding.GetByteCount(value) > MaximumTextBytes)
        {
            throw new NotSupportedException("The audio runtime identity is unavailable or exceeds its UTF-8 bound.");
        }
        writer.Write(value);
    }
}
