using System.Security.Cryptography;
using NeversoftMultitool.Core.Formats.Mesh.Psx;
using NeversoftMultitool.Core.Formats.Trg;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Source-revision-gated N-Gage boot bank selection; no gameplay visibility is evaluated.</summary>
internal static class NgageStartupScene
{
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
        var level = stem.EndsWith("_2", StringComparison.OrdinalIgnoreCase) ||
                    stem.EndsWith("_h", StringComparison.OrdinalIgnoreCase)
            ? stem[..^2]
            : stem;
        var triggerName = level + "_t.trg";
        var bytes = source.TryReadCompanion(triggerName)
                    ?? throw new InvalidDataException(
                        "Explicit N-Gage startup selection requires its original trigger companion");
        token.ThrowIfCancellationRequested();
        if (bytes.Length > 4 * 1024 * 1024 || !NgageSceneProfile.IsKnownTriggerRevision(bytes))
        {
            throw new InvalidDataException("Unsupported N-Gage trigger revision for explicit startup selection");
        }

        using var reader = new BinaryReader(new MemoryStream(bytes, false));
        var trigger = TrgFile.Parse(reader, triggerName);
        if (!trigger.Nodes.Where(node => node.Commands != null).SelectMany(node => node.Commands!)
                .Any(command => command.Opcode == 0x80 && command.Args is { Count: > 0 }
                                                       && command.Args[0] is string name &&
                                                       name.Equals(stem, StringComparison.OrdinalIgnoreCase)))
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

        var bootNodes = trigger.Nodes.Where(node => node.TypeId == (useAutoexec2
            ? TrgNodeMetadata.TypeAutoexec2
            : TrgNodeMetadata.TypeAutoexec)).Select(node => node.Index).ToArray();
        var spooledRegions = bootNodes.SelectMany(index => trigger.Nodes[index].Commands ?? [])
            .Where(command => command.Opcode == 0x7E && command.Args is { Count: > 0 } && command.Args[0] is string)
            .Select(command => (string)command.Args![0] + ".psx").Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var bankName = selected.NamesBank ? selected.BankName + ".psx" : "";
        PsxMeshFile? bank = null;
        string? bankHash = null;
        if (bankName.Length > 0)
        {
            token.ThrowIfCancellationRequested();
            var bankBytes = source.TryReadCompanion(bankName)
                            ?? throw new InvalidDataException(
                                "The selected N-Gage startup bank is absent; no filename fallback is permitted");
            if (bankBytes.Length > 4 * 1024 * 1024)
            {
                throw new InvalidDataException("N-Gage bank exceeds four MiB");
            }

            bank = PsxMeshFile.Parse(bankBytes) ??
                   throw new InvalidDataException("Invalid selected N-Gage object bank");
            bankHash = Hash(bankBytes);
        }

        return new Resolution(level, geometryName, triggerName, Hash(bytes), trigger, state, useAutoexec2, bootNodes,
            bankName, bankHash, bank, spooledRegions);
    }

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
