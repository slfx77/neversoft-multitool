using System.Security.Cryptography;
using NeversoftMultitool.Core.Formats.Mesh.Psx;
using NeversoftMultitool.Core.Formats.Trg;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Source-revision-gated N-Gage boot bank selection; no gameplay visibility is evaluated.</summary>
internal static class NgageStartupScene
{
    internal const int MaxResourceBytes = 4 * 1024 * 1024;

    internal static bool IsRegisteredRegion(AssetSource source, CancellationToken token) =>
        TryReadRegisteredTrigger(source, token) is not null;

    internal static TrgFile? TryReadRegisteredTrigger(AssetSource source, CancellationToken token)
    {
        var stem = Path.GetFileNameWithoutExtension(source.EntryName);
        var triggerName = LevelStem(stem) + "_t.trg";
        try
        {
            using var stream = source.TryOpenCompanion(triggerName, MaxResourceBytes, token);
            if (stream is null || stream.Length is <= 0 or > MaxResourceBytes)
                return null;
            var bytes = new byte[checked((int)stream.Length)];
            stream.ReadExactly(bytes);
            token.ThrowIfCancellationRequested();
            if (!NgageSceneProfile.IsKnownTriggerRevision(bytes))
                return null;
            using var reader = new BinaryReader(new MemoryStream(bytes, false));
            var trigger = TrgFile.Parse(reader, triggerName);
            return RegistersRegion(trigger, stem) ? trigger : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or NotSupportedException)
        {
            token.ThrowIfCancellationRequested();
            return null;
        }
    }

    internal static Resolution Resolve(AssetSource source, string geometryName, NgageStartupSelection state,
        CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(state);
        if (state.Players is not (1 or 2))
        {
            throw new ArgumentOutOfRangeException(nameof(state), "N-Gage player count must be one or two");
        }

        if (!Path.GetExtension(geometryName).Equals(".psx", StringComparison.OrdinalIgnoreCase)
            || Path.GetFileName(geometryName) != geometryName)
        {
            throw new InvalidDataException("N-Gage geometry must be a PSX member basename");
        }

        var stem = Path.GetFileNameWithoutExtension(geometryName);
        var level = LevelStem(stem);
        var triggerName = level + "_t.trg";
        var bytes = source.TryReadCompanion(triggerName)
                    ?? throw new InvalidDataException(
                        "Explicit N-Gage startup selection requires its original trigger companion");
        token.ThrowIfCancellationRequested();
        if (bytes.Length > MaxResourceBytes || !NgageSceneProfile.IsKnownTriggerRevision(bytes))
        {
            throw new InvalidDataException("Unsupported N-Gage trigger revision for explicit startup selection");
        }

        using var reader = new BinaryReader(new MemoryStream(bytes, false));
        var trigger = TrgFile.Parse(reader, triggerName);
        if (!RegistersRegion(trigger, stem))
        {
            throw new InvalidDataException("N-Gage trigger does not register the selected geometry region");
        }

        var useAutoexec2 = state.Players == 2 && state.NativeMode != 10
                                              && trigger.Nodes.Any(node =>
                                                  node.TypeId == TrgNodeMetadata.TypeAutoexec2);
        // The native mode-10 exception deliberately follows the ordinary
        // AUTOEXEC path even with two players. Reuse the proven PS1 command
        // ordering/last-SetObjFile logic after applying this exact condition.
        if (!PsxTrgBootScript.TryResolveBank(trigger, useAutoexec2, out var selected))
        {
            throw new InvalidDataException("N-Gage trigger has no selected startup script");
        }

        var bootNodes = TrgBootNodeSelection.Select(trigger, useAutoexec2);
        var spooledRegions = ReadSpooledRegions(bootNodes);
        var bankName = selected.NamesBank ? selected.BankName + ".psx" : "";
        PsxMeshFile? bank = null;
        string? bankHash = null;
        if (bankName.Length > 0)
        {
            token.ThrowIfCancellationRequested();
            var bankBytes = source.TryReadCompanion(bankName)
                            ?? throw new InvalidDataException(
                                "The selected N-Gage startup bank is absent; no filename fallback is permitted");
            if (bankBytes.Length > MaxResourceBytes)
            {
                throw new InvalidDataException("N-Gage bank exceeds four MiB");
            }

            bank = PsxMeshFile.Parse(bankBytes) ??
                   throw new InvalidDataException("Invalid selected N-Gage object bank");
            bankHash = Hash(bankBytes);
        }

        return new Resolution(level, geometryName, triggerName, Hash(bytes), trigger, state, useAutoexec2,
            bootNodes.Select(node => node.Index).ToArray(), bankName, bankHash, bank, spooledRegions);
    }

    /// <summary>Supplies libraries for the browser's existing region default when its bank is the authored selection.</summary>
    internal static string[]? ReadDefaultLibraries(TrgFile trigger, string geometryName, string bankName)
    {
        var stem = Path.GetFileNameWithoutExtension(geometryName);
        var twoPlayer = LevelStem(stem).Length != stem.Length;
        if (!RegistersRegion(trigger, stem) ||
            !PsxTrgBootScript.TryResolveBank(trigger, twoPlayer, out var selected) || !selected.NamesBank ||
            !bankName.Equals(selected.BankName + ".psx", StringComparison.OrdinalIgnoreCase))
            return null;
        return ReadSpooledRegions(TrgBootNodeSelection.Select(trigger, twoPlayer));
    }

    /// <summary>Model regions which the verified trigger spools but never attaches as environments.</summary>
    /// <remarks>
    ///     Retail ARM 0x4A6D50 branches on the spool type: type one (0x80) calls the environment-list
    ///     attachment at 0x4A6D78; type zero (0x7E) only initializes the resource at 0x4A6DB0.
    ///     Selecting a bank (0x8E) does not submit its stored object instances.
    /// </remarks>
    internal static IReadOnlySet<string> ResourceOnlyRegions(TrgFile trigger) =>
        trigger.Nodes.SelectMany(node => node.Commands ?? [])
            .Where(command => command is { Opcode: 0x7E, Args: [string name, ..] } &&
                              !PsxEnvironmentSpool.Registers(trigger, name))
            .Select(command => (string)command.Args![0] + ".psx")
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

    private static string LevelStem(string stem) =>
        stem.EndsWith("_2", StringComparison.OrdinalIgnoreCase) || stem.EndsWith("_h", StringComparison.OrdinalIgnoreCase)
            ? stem[..^2] : stem;

    private static bool RegistersRegion(TrgFile trigger, string stem) =>
        trigger.Nodes.SelectMany(node => node.Commands ?? [])
            .Any(command => command is { Opcode: 0x80, Args: [string name, ..] } &&
                            name.Equals(stem, StringComparison.OrdinalIgnoreCase));

    private static string[] ReadSpooledRegions(List<TrgNode> bootNodes) =>
        bootNodes.SelectMany(node => node.Commands ?? [])
            .Where(command => command is { Opcode: 0x7E, Args: [string, ..] })
            .Select(command => (string)command.Args![0] + ".psx").Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

    private static string Hash(byte[] bytes)
    {
        return Convert.ToHexStringLower(SHA256.HashData(bytes));
    }

    internal sealed record Resolution(
        string LevelStem,
        string GeometryName,
        string TriggerName,
        string TriggerSha256,
        TrgFile Trigger,
        NgageStartupSelection State,
        bool UsesAutoexec2,
        int[] BootNodeIndices,
        string BankName,
        string? BankSha256,
        PsxMeshFile? Bank,
        string[] SpooledRegions)
    {
        internal MeshCompanionResolver.PsxLevelCompanions Companions => new(LevelStem, BankName, true);
    }
}
