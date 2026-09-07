using System.Buffers.Binary;
using System.Collections.Frozen;
using System.Security.Cryptography;

namespace NeversoftMultitool.Core.Formats.Audio;

/// <summary>
///     A build-pinned game-level alias-to-BFX table recovered from executable
///     code. This is intentionally separate from the cross-platform raw cue
///     fields: only the cue alias participates in this proven N64 join.
/// </summary>
public sealed record N64CompiledSfxAliasMap(
    string Build,
    string BootSha256,
    int LookupRoutineOffset,
    int LookupRoutineLength,
    string LookupRoutineSha256,
    int TableOffset,
    string TableSha256,
    int MaximumAliasInclusive,
    int EffectCount,
    int TableEntrySize,
    uint CueAliasMask,
    uint ExplicitNoTargetRaw,
    uint EffectIndexMask,
    uint RoutingFlagsMask,
    uint StateDependentTargetFlagsMask,
    IReadOnlySet<uint>? AllowedRoutingFlagsRaw,
    IReadOnlyList<N64CompiledSfxEvidenceRange> PinnedEvidenceRanges,
    N64CompiledSfxCueOwnerLayout? CueOwnerLayout,
    IReadOnlyDictionary<N64CompiledSfxCueContextKey, N64CompiledSfxCueContextResolution>
        ContextualResolutions,
    IReadOnlyDictionary<uint, N64CompiledSfxDynamicAliasRule> DynamicOverrideRules,
    IReadOnlyDictionary<uint, N64CompiledSfxDynamicTargetRule> DynamicTargetRules,
    IReadOnlyList<uint> StaticTableRaw)
{
    public IReadOnlySet<uint> DynamicOverrideAliases { get; } =
        DynamicOverrideRules.Keys.ToFrozenSet();

    public N64CompiledSfxAliasResolution Resolve(
        uint alias,
        string? cueSource = null,
        string? cueBankSha256 = null)
    {
        var lookupAlias = alias & CueAliasMask;
        if (lookupAlias > (uint)MaximumAliasInclusive)
        {
            return new N64CompiledSfxAliasResolution(
                alias,
                lookupAlias,
                N64CompiledSfxAliasMapResolver.OutsidePinnedTableStatus,
                null,
                null,
                null,
                N64CompiledSfxAliasMapResolver.OutsidePinnedTableBasis,
                null);
        }

        if (cueSource != null && cueBankSha256 != null &&
            ContextualResolutions.TryGetValue(
                new N64CompiledSfxCueContextKey(cueSource, cueBankSha256, lookupAlias),
                out var contextual))
        {
            if (contextual.CompiledTargetRaw is { } contextualTarget)
            {
                return ResolveTarget(
                    alias,
                    lookupAlias,
                    contextualTarget,
                    contextual.ResolutionBasis);
            }

            return new N64CompiledSfxAliasResolution(
                alias,
                lookupAlias,
                N64CompiledSfxAliasMapResolver.DynamicOverrideStatus,
                null,
                null,
                null,
                contextual.ResolutionBasis,
                contextual.StateDependentRule);
        }

        if (DynamicOverrideRules.TryGetValue(lookupAlias, out var dynamicRule))
        {
            return new N64CompiledSfxAliasResolution(
                alias,
                lookupAlias,
                N64CompiledSfxAliasMapResolver.DynamicOverrideStatus,
                null,
                null,
                null,
                N64CompiledSfxAliasMapResolver.ExecutableStateBranchBasis,
                dynamicRule);
        }

        var raw = StaticTableRaw[(int)lookupAlias];
        return ResolveTarget(
            alias,
            lookupAlias,
            raw,
            N64CompiledSfxAliasMapResolver.CompiledTableBasis);
    }

    private N64CompiledSfxAliasResolution ResolveTarget(
        uint alias,
        uint lookupAlias,
        uint raw,
        string resolutionBasis)
    {
        if (raw == ExplicitNoTargetRaw)
        {
            return new N64CompiledSfxAliasResolution(
                alias,
                lookupAlias,
                N64CompiledSfxAliasMapResolver.ExplicitlyUnmappedStatus,
                raw,
                null,
                null,
                resolutionBasis,
                null);
        }

        if ((raw & StateDependentTargetFlagsMask) != 0)
        {
            if (!DynamicTargetRules.TryGetValue(raw, out var targetRule))
            {
                throw new InvalidDataException(
                    $"compiled target 0x{raw:X8} sets a state-dependent flag but has no " +
                    "executable-pinned state rule");
            }

            return new N64CompiledSfxAliasResolution(
                alias,
                lookupAlias,
                N64CompiledSfxAliasMapResolver.DynamicOverrideStatus,
                raw,
                null,
                raw & RoutingFlagsMask,
                N64CompiledSfxAliasMapResolver.ExecutableTargetStateBranchBasis,
                new N64CompiledSfxDynamicAliasRule(
                    lookupAlias,
                    targetRule.SelectorBasis,
                    targetRule.Cases));
        }

        return new N64CompiledSfxAliasResolution(
            alias,
            lookupAlias,
            N64CompiledSfxAliasMapResolver.ResolvedStatus,
            raw,
            checked((int)(raw & EffectIndexMask)),
            raw & RoutingFlagsMask,
            resolutionBasis,
            null);
    }

    public int? DecodeEffectIndex(uint compiledTargetRaw) =>
        compiledTargetRaw == ExplicitNoTargetRaw ||
        (compiledTargetRaw & StateDependentTargetFlagsMask) != 0
            ? null
            : checked((int)(compiledTargetRaw & EffectIndexMask));

    public uint? DecodeRoutingFlags(uint compiledTargetRaw) =>
        compiledTargetRaw == ExplicitNoTargetRaw ||
        (compiledTargetRaw & StateDependentTargetFlagsMask) != 0
            ? null
            : compiledTargetRaw & RoutingFlagsMask;
}

public sealed record N64CompiledSfxAliasResolution(
    uint Alias,
    uint LookupAlias,
    string Status,
    uint? CompiledTargetRaw,
    int? EffectIndex,
    uint? RoutingFlagsRaw,
    string ResolutionBasis,
    N64CompiledSfxDynamicAliasRule? DynamicRule);

public readonly record struct N64CompiledSfxCueContextKey(
    string Source,
    string BankSha256,
    uint Alias);

/// <summary>
///     A state branch narrowed only when the exact boot, carved source path,
///     bank bytes, alias, and runtime-owner lifetime all match independently
///     audited ownership evidence. The audited production maps currently leave
///     this collection empty and therefore require live state before narrowing.
/// </summary>
public sealed record N64CompiledSfxCueContextResolution(
    string Source,
    string BankSha256,
    uint Alias,
    string ResolutionBasis,
    uint OwnerLevelIndex,
    ushort OwnerSelector,
    uint? ActiveStateAddress,
    string OwnerStateBasis,
    uint? CompiledTargetRaw,
    N64CompiledSfxDynamicAliasRule? StateDependentRule);

/// <summary>
///     Structured executable layout describing runtime owner selectors and
///     optional per-owner active-state fields. It does not, by itself, bind a
///     carved cue bank to the live owner at playback time.
/// </summary>
public sealed record N64CompiledSfxCueOwnerLayout(
    uint OwnerIndexRamAddress,
    int DescriptorTableOffset,
    uint DescriptorTableRamAddress,
    int DescriptorEntryStride,
    uint? ActiveRecordBaseRamAddress,
    int? ActiveRecordStride,
    int? ActiveRecordFieldOffset);

/// <summary>
///     An additional SHA-pinned executable code or data range needed to prove
///     a compiled table's ownership, duplicated call path, or target encoding.
/// </summary>
public sealed record N64CompiledSfxEvidenceRange(
    string Kind,
    string Purpose,
    int Offset,
    int Length,
    string Sha256);

/// <summary>
///     State-dependent branches recovered from one SHA-pinned executable
///     lookup routine. Conditions deliberately name raw MIPS state reads rather
///     than assigning unproved gameplay meanings to them. A null case target is
///     an explicitly retained outcome that the pinned runtime-state evidence
///     does not establish.
/// </summary>
public sealed record N64CompiledSfxDynamicAliasRule(
    uint Alias,
    string SelectorBasis,
    IReadOnlyList<N64CompiledSfxDynamicAliasCase> Cases);

/// <summary>
///     One exhaustive branch of a dynamic alias lookup. A target of
///     the map's <c>ExplicitNoTargetRaw</c> value is an explicit no-target
///     return, not an unknown.
/// </summary>
public sealed record N64CompiledSfxDynamicAliasCase(
    string Condition,
    uint? CompiledTargetRaw);

/// <summary>
///     A second-stage executable branch selected by a flag in an already
///     resolved compiled target. The table target is not a fixed BFX index
///     until the named live state is known.
/// </summary>
public sealed record N64CompiledSfxDynamicTargetRule(
    uint CompiledTargetRaw,
    string SelectorBasis,
    IReadOnlyList<N64CompiledSfxDynamicAliasCase> Cases);

/// <summary>
///     Resolves only executable tables independently pinned in the audited
///     final THPS2, THPS3, and Spider-Man N64 boots. THPS1 contains no carved
///     cue banks and is not assigned a speculative alias table.
/// </summary>
public static class N64CompiledSfxAliasMapResolver
{
    public const string DetectionBasis =
        "exactBootSha256PlaybackCodeCompiledAliasTableAndStateBranches";
    public const string ResolvedStatus = "resolved";
    public const string ExplicitlyUnmappedStatus = "explicitlyUnmapped";
    public const string DynamicOverrideStatus = "stateDependentRuntimeResolution";
    public const string OutsidePinnedTableStatus = "outsidePinnedTable";
    public const string CompiledTableBasis = "exactPinnedCompiledAliasTable";
    public const string ExecutableStateBranchBasis = "exactPinnedExecutableStateBranch";
    public const string ExecutableTargetStateBranchBasis =
        "exactPinnedExecutableCompiledTargetStateBranch";
    public const string ContextualOwnerBranchBasis =
        "exactPinnedCueBankRuntimeOwnerAndExecutableBranch";
    public const string OutsidePinnedTableBasis = "outsidePinnedCompiledAliasTable";
    public const string CodeEvidenceKind = "code";
    public const string DataEvidenceKind = "data";

    public const uint EffectIndexMask = 0x03FF;
    internal const uint DefaultPackedHighBitsMask = 0xFC00;
    internal const uint ThpsRoutingFlagsMask = 0x7C00;
    internal const uint ThpsStateDependentTargetFlagsMask = 0x8000;

    internal const int Thps2LookupRoutineOffset = 0x1219C;
    internal const int Thps2LookupRoutineLength = 0x230;
    internal const string Thps2LookupRoutineSha256 =
        "71D5DB520DC4985DCA0F775B3DFB035B7B02B4F077F52356792BA0CCD38E6C42";
    internal const int Thps2CueParserOffset = 0x12EAC;
    internal const int Thps2CueParserLength = 0x158;
    internal const string Thps2CueParserSha256 =
        "B5FE669E6E7F77FF72E1369AA23DD0F632D0D702B7F9A54C75B2AB0430F2E72A";
    internal const int Thps2TableOffset = 0xC4450;
    internal const int Thps2MaximumAliasInclusive = 395;
    internal const string Thps2TableSha256 =
        "C948CEC93EE6EA776E5B397E7A6C4CB1069F7BE2CD45E7C67502ECF6AFAE20AB";
    internal const int Thps2EffectCount = 322;
    internal const int Thps2OwnerDescriptorTableOffset = 0xC6550;
    internal const uint Thps2OwnerIndexRamAddress = 0x800E4A84;
    internal const uint Thps2OwnerDescriptorTableRamAddress = 0x800DD070;
    internal const int Thps2OwnerDescriptorEntryStride = 0x10;
    internal const uint Thps2ActiveRecordBaseRamAddress = 0x800F0E80;
    internal const int Thps2ActiveRecordStride = 0x180;
    internal const int Thps2ActiveRecordFieldOffset = 0x44;

    internal const int Thps3LookupRoutineOffset = 0x110BC;
    internal const int Thps3LookupRoutineLength = 0x54;
    internal const string Thps3LookupRoutineSha256 =
        "0E13279B2E559FD1EA027CC8B6E289E0B5FAF3190777B2897E8BCDAFAFDB2378";
    internal const int Thps3CueParserOffset = 0x11A48;
    internal const int Thps3CueParserLength = 0x158;
    internal const string Thps3CueParserSha256 =
        "E8D8371CD6FD58A2A86EE843B6264734D0BC347F897BA993E5CA8AAA5FF6A403";
    internal const int Thps3TableOffset = 0xC9160;
    internal const int Thps3MaximumAliasInclusive = 472;
    internal const string Thps3TableSha256 =
        "C7D992C17AD48D77A51BED25AFC90A9EAECD95443095C4E4AA682B3FE00F26FE";
    internal const int Thps3EffectCount = 186;

    internal const int SpiderManLookupRoutineOffset = 0x19990;
    internal const int SpiderManLookupRoutineLength = 0xE8;
    internal const string SpiderManLookupRoutineSha256 =
        "871E6AF76CEAAB13E49DA0B826C8890DC48353E4FC7870BF4D3AE9CFF81912B5";
    internal const int SpiderManCueParserOffset = 0x19614;
    internal const int SpiderManCueParserLength = 0x134;
    internal const string SpiderManCueParserSha256 =
        "27D0336C7CDAB25437C9875096F50F41B90B87651C84FA50A05629EEDB38DFD2";
    internal const int SpiderManSecondLookupRoutineOffset = 0x19E5C;
    internal const int SpiderManSecondLookupRoutineLength = 0xE8;
    internal const string SpiderManSecondLookupRoutineSha256 =
        "C2FDAF2195751D3D62A75C6B51801ACF61205091A1185A938173F03E66D29CD6";
    internal const int SpiderManPackedClassHelperOffset = 0x18FF4;
    internal const int SpiderManPackedClassHelperLength = 0x620;
    internal const string SpiderManPackedClassHelperSha256 =
        "B02F14968AF95EA1AA170232C108242E7B137AB58DCDDC1B190BEAF0C682A286";
    internal const int SpiderManDirectLookupHelperOffset = 0x1A2F8;
    internal const int SpiderManDirectLookupHelperLength = 0xE0;
    internal const string SpiderManDirectLookupHelperSha256 =
        "5E3B08A20A3FACA95B7D6C99E7649B5917AD1B14CEEC5725230C5044893C9AE1";
    internal const int SpiderManQueuedEffectStartOffset = 0xC3E50;
    internal const int SpiderManQueuedEffectStartLength = 0x16C;
    internal const string SpiderManQueuedEffectStartSha256 =
        "7D0565DD98F5CD6B43610DED167BC088AF377F8CF8B11BF800CD0D906D51D633";
    internal const int SpiderManHandleVolumeSetterOffset = 0xC5CDC;
    internal const int SpiderManHandleVolumeSetterLength = 0x58;
    internal const string SpiderManHandleVolumeSetterSha256 =
        "EFE3FA9D45E94C8632657BC1A76D518F89235AC651D1E097E6DD58678E51F87F";
    internal const int SpiderManTableOffset = 0xCFB58;
    internal const int SpiderManMaximumAliasInclusive = 481;
    internal const string SpiderManTableSha256 =
        "56102795512EC3FE2D1375CCFD5CEBD93A69CCC6156E23900D6223EA84235FE7";
    internal const int SpiderManEffectCount = 994;
    internal const uint SpiderManExplicitNoTargetRaw = 0x00000FA0;
    internal const uint SpiderManEffectIndexMask = 0x0000FFFF;
    internal const uint SpiderManRoutingFlagsMask = 0x001F0000;

    private static readonly IReadOnlyDictionary<uint, N64CompiledSfxDynamicAliasRule>
        Thps2DynamicOverrides = new Dictionary<uint, N64CompiledSfxDynamicAliasRule>
        {
            [0xF4] = new(
                0xF4,
                "f32@800DBF90 ordered comparison with zero",
                [
                    new("f32@800DBF90 <= 0; reset it from f32@80016E58", 0x0023),
                    new("otherwise (greater than zero or unordered)", 0xFFFF)
                ]),
            [0x13C] = new(
                0x13C,
                "u16@800E4A86 jump-table index",
                [
                    new("u16@800E4A86 == 0", 0x0139),
                    new("u16@800E4A86 == 1", 0x0003),
                    new("u16@800E4A86 == 2", 0xFFFF),
                    new("u16@800E4A86 == 3", 0x00AF),
                    new("u16@800E4A86 == 4", 0x0118),
                    new("u16@800E4A86 == 5", 0xFFFF),
                    new("u16@800E4A86 == 6", 0x00BE),
                    new("u16@800E4A86 > 6", 0xFFFF)
                ]),
            [0x156] = new(
                0x156,
                "u16@(800DD070 + u32@800E4A84 * 16)",
                [
                    new("selector == 0x0067", 0x008A),
                    new("selector == 0x0073", 0x0098),
                    new("selector == 0x007F", 0x0022),
                    new("otherwise", 0xFFFF)
                ]),
            [0x157] = new(
                0x157,
                "u16@(800DD070 + u32@800E4A84 * 16)",
                [
                    new("selector == 0x0067", 0x0086),
                    new("selector == 0x0073 or selector == 0x007F", 0x0080),
                    new("otherwise", 0xFFFF)
                ]),
            [0x158] = new(
                0x158,
                "guards u32@800E84D0 == 1 and " +
                "u32@(800F0E80 + u32@800E4A84 * 0x180 + 0x44) != 0, then " +
                "u16@(800DD070 + u32@800E4A84 * 16)",
                [
                    new("guards pass and selector == 0x0060", 0x0058),
                    new("guards pass and selector == 0x0079", 0x0119),
                    new("guards pass and selector == 0x0033", 0x00BF),
                    new("guards fail", 0xFFFF),
                    new(
                        "guards pass and selector has any other value; function return is not established",
                        null)
                ])
        }.ToFrozenDictionary();

    private static readonly IReadOnlyDictionary<uint, N64CompiledSfxDynamicTargetRule>
        Thps2DynamicTargets = BuildDynamicTargetRules(
            "u32@(manager 800DBDA0 + 0x1DC)",
            [
                (0x80C6, 0x0059),
                (0x80C9, 0x004C),
                (0x80CA, 0x004D),
                (0x80CB, 0x004E),
                (0x80CC, 0x004D),
                (0x80CD, 0x004F),
                (0x80CE, 0x0050),
                (0x80CF, 0x005C),
                (0x80D0, 0x005B),
                (0x80D1, 0x005C)
            ]);

    private static readonly IReadOnlyDictionary<uint, N64CompiledSfxDynamicTargetRule>
        Thps3DynamicTargets = BuildDynamicTargetRules(
            "u32@(manager 800E0B50 + 0x1DC)",
            [
                (0x8045, 0x0048),
                (0x8046, 0x0048),
                (0x8047, 0x0033),
                (0x806A, 0x0034),
                (0x806B, 0x0034),
                (0x806C, 0x0035),
                (0x806D, 0x0035),
                (0x806E, 0x0035),
                (0x8071, 0x0038),
                (0x80B7, 0x0000)
            ]);

    private static readonly IReadOnlyDictionary<
        N64CompiledSfxCueContextKey,
        N64CompiledSfxCueContextResolution> NoContextualResolutions =
        new Dictionary<N64CompiledSfxCueContextKey, N64CompiledSfxCueContextResolution>()
            .ToFrozenDictionary();

    // The THPS3 routine checks these four legacy aliases but returns FFFF for
    // every one before consulting the table. They are exact no-targets rather
    // than state-dependent overrides, and no audited THPS3 cue uses them.
    private static readonly IReadOnlyDictionary<uint, N64CompiledSfxDynamicAliasRule>
        NoDynamicOverrides = new Dictionary<uint, N64CompiledSfxDynamicAliasRule>()
            .ToFrozenDictionary();

    private static readonly IReadOnlyDictionary<uint, N64CompiledSfxDynamicTargetRule>
        NoDynamicTargets = new Dictionary<uint, N64CompiledSfxDynamicTargetRule>()
            .ToFrozenDictionary();

    private static readonly N64CompiledSfxCueOwnerLayout Thps2CueOwnerLayout = new(
        Thps2OwnerIndexRamAddress,
        Thps2OwnerDescriptorTableOffset,
        Thps2OwnerDescriptorTableRamAddress,
        Thps2OwnerDescriptorEntryStride,
        Thps2ActiveRecordBaseRamAddress,
        Thps2ActiveRecordStride,
        Thps2ActiveRecordFieldOffset);

    private static readonly IReadOnlySet<uint> SpiderManAllowedRoutingFlags = new uint[]
    {
        0,
        0x00010000,
        0x00020000,
        0x00040000,
        0x00080000,
        0x00100000
    }.ToFrozenSet();

    private static readonly IReadOnlyList<N64CompiledSfxEvidenceRange>
        SpiderManPinnedEvidenceRanges =
        [
            new(
                CodeEvidenceKind,
                "cue parser: big-endian record +8 u32 copied unchanged into the runtime alias list",
                SpiderManCueParserOffset,
                SpiderManCueParserLength,
                SpiderManCueParserSha256),
            new(
                CodeEvidenceKind,
                "second cue playback path: alias table load and full packed no-target comparison",
                SpiderManSecondLookupRoutineOffset,
                SpiderManSecondLookupRoutineLength,
                SpiderManSecondLookupRoutineSha256),
            new(
                CodeEvidenceKind,
                "packed target class-bit dispatch and effect-index handoff",
                SpiderManPackedClassHelperOffset,
                SpiderManPackedClassHelperLength,
                SpiderManPackedClassHelperSha256),
            new(
                CodeEvidenceKind,
                "direct full-u32 alias table index, no-target comparison, and packed target handoff",
                SpiderManDirectLookupHelperOffset,
                SpiderManDirectLookupHelperLength,
                SpiderManDirectLookupHelperSha256),
            new(CodeEvidenceKind,
                "non-positional cue consumer including Q4.12 cue-volume scaling and route handoff",
                0x19980, 0x3F8,
                "838B7B4EFC5D0764A16C55DB847F06DA5AD97C088EE8A662CB0B168EA5C495B1"),
            new(CodeEvidenceKind,
                "non-positional cue-volume load and Q4.12 scaling",
                0x19A6C, 0x2C,
                "7D9B808F8C79298C3C4F3E73BC8CE88C6D446327B0D6597DE9CC7D7B3F43B149"),
            new(CodeEvidenceKind,
                "positional cue consumer including falloff and Q4.12 cue-volume scaling",
                0x19E40, 0x41C,
                "2AFFB083F8E062A56BB6E8534D375F8094D4EEE22D057A5902B7B8C6D90E2CCB"),
            new(CodeEvidenceKind,
                "positional cue falloff and cue-volume operand loads",
                0x19F38, 0x38,
                "CF42C6D875962913AE99609C8649643394244C497E601F3B04BA68EBC154FF0E"),
            new(CodeEvidenceKind,
                "direct positional cue falloff and cue-volume operand loads",
                0x1A37C, 0x2C,
                "186241D0277C5CF1BBDDCBF02795707186FA8B828C354AFB6554AEAE6362E478"),
            new(CodeEvidenceKind,
                "queued effect start forwards the route's exact u8 volume to the Sound Tools handle",
                SpiderManQueuedEffectStartOffset,
                SpiderManQueuedEffectStartLength,
                SpiderManQueuedEffectStartSha256),
            new(CodeEvidenceKind,
                "Sound Tools handle-volume setter writes the supplied signed volume to every owned channel",
                SpiderManHandleVolumeSetterOffset,
                SpiderManHandleVolumeSetterLength,
                SpiderManHandleVolumeSetterSha256),
            new(CodeEvidenceKind,
                "positional distance attenuation helper",
                0x93374, 0x11C,
                "81509472315BDF0CF158D6B436EB20BF913DB174AFC09270A8A96289245452B0")
        ];

    private static readonly IReadOnlyList<N64CompiledSfxEvidenceRange>
        Thps2PinnedEvidenceRanges =
        [
            new(CodeEvidenceKind,
                "cue parser: first-boundary terminator, record stride, and low-u16 alias load",
                Thps2CueParserOffset, Thps2CueParserLength, Thps2CueParserSha256),
            new(DataEvidenceKind,
                "level descriptor selector table used by runtime state branches",
                Thps2OwnerDescriptorTableOffset, 0xA0,
                "696845B42634B95F560E983276B2D8CF481B3B3C1850396E8057D6BBA156C14C"),
            new(CodeEvidenceKind, "cue lookup caller 1 and FFFF no-play branch", 0x131E8, 0x20,
                "391E2D63C3B106A150B6C8ADE9D6A991CE67BCBA6475EEFA2FBAC560EC3904CF"),
            new(CodeEvidenceKind, "cue lookup caller 2 and FFFF no-play branch", 0x13390, 0x20,
                "192C99FAC3459FB81423C883A565ECD82B1ECAF10ABBA2A3673139D04EF9905C"),
            new(CodeEvidenceKind, "cue lookup caller 3 and FFFF no-play branch", 0x1362C, 0x20,
                "4BD3203476D11679FA0DD693ADB444CCE8073EF38493F7022153FB48AD63870F"),
            new(CodeEvidenceKind, "cue lookup caller 4 and FFFF no-play branch", 0x137F4, 0x20,
                "D92572E1C73617EE1C5B300231F7D76D566108173EE2C0838C267F2EE39555D3"),
            new(CodeEvidenceKind, "cue lookup caller 5 and FFFF no-play branch", 0x13C24, 0x20,
                "245457204A54DE36C58A616D99662D5E4927BA2DA59F0166E889E3652B4CDE58"),
            new(CodeEvidenceKind, "cue lookup caller 6 and FFFF no-play branch", 0x13DB0, 0x20,
                "2FEBF0464B4E69543229363DD8C4712B89E767238E5316503FF9D4FF74DD8736"),
            new(CodeEvidenceKind,
                "first non-positional consumer; alias target only and no cue-field array access",
                0x13184, 0x1B8,
                "86043133CE2177FCBE1A2788AEC4B39665EF388FC77E55AD7A4717E18400AD8D"),
            new(CodeEvidenceKind,
                "second non-positional consumer; alias target only and no cue-field array access",
                0x1333C, 0x1B8,
                "27FBC44E4FAD1E9061C77CF59AFF9684D7BF2354C7C345A7512C63EA8AD9E2FC"),
            new(CodeEvidenceKind,
                "first positional consumer falloff load from runtime record word two",
                0x136F0, 0x44,
                "7D750C63E44CB7CFF325735EAE9EAC043AB5DB32B8EF0CEBEDEFFEFB7230BEE6"),
            new(CodeEvidenceKind,
                "second positional consumer falloff load from runtime record word two",
                0x138B4, 0x44,
                "CD5CFE0AC61D2589F3203B5F9861F5AEB3DEC741DBBE2474A6783F1577DED614"),
            new(CodeEvidenceKind,
                "positional distance attenuation helper",
                0x8EC38, 0x234,
                "9D70C6A8777D9FA56B6CA418E77782AE122ED71D3297F8BFDB99C54A807A2933"),
            new(CodeEvidenceKind,
                "compiled target route-class dispatcher and effect-index handoff",
                0x12800, 0x328,
                "52CEE2B8D54A6F226AAB6DB90BBD430055B7228E63263026585D95DB9C4A77A6"),
            new(CodeEvidenceKind,
                "compiled target bit 0x8000 live-state remap helper",
                0x13B5C, 0x8C,
                "749BB33BC884E62E0D2C66496D2BAE1059FF42927A6531B63A9127684A3AE893"),
            new(DataEvidenceKind,
                "compiled target bit 0x8000 remap jump table",
                0x418, 0x30,
                "CA16C59F4E04749AAFBCD28547A00EB4694526A86EA871286D441F61023D1403")
        ];

    private static readonly IReadOnlyList<N64CompiledSfxEvidenceRange>
        Thps3PinnedEvidenceRanges =
        [
            new(CodeEvidenceKind,
                "cue parser: first-boundary terminator, record stride, and low-u16 alias load",
                Thps3CueParserOffset, Thps3CueParserLength, Thps3CueParserSha256),
            new(CodeEvidenceKind, "cue lookup caller 1 and FFFF no-play branch", 0x11D84, 0x20,
                "C0A11D283BCB5BAE06ED66BBA4EBE250C278C5946FEB0B1D87BF2BB2A15B4D15"),
            new(CodeEvidenceKind, "cue lookup caller 2 and FFFF no-play branch", 0x11F2C, 0x20,
                "9E3BBD34687138D748C5DA77936F3B44AA4B371019A8C2B758C04A5DB862124A"),
            new(CodeEvidenceKind, "cue lookup caller 3 and FFFF no-play branch", 0x12174, 0x20,
                "BFFA39FECCE6B1FE5FA016D8EF0748BB5359831B63067C15F90965B18726155B"),
            new(CodeEvidenceKind, "cue lookup caller 4 and FFFF no-play branch", 0x1235C, 0x20,
                "E60C3334C2A63538C947D7C813D1D58026566CC3BB8524C85646AC32D8C2C631"),
            new(CodeEvidenceKind, "cue lookup caller 5 and FFFF no-play branch", 0x12774, 0x20,
                "82BEE920110BFD23CD7423ED46992FADDE2DCC283830F196D5874176E1E9E4B2"),
            new(CodeEvidenceKind, "cue lookup caller 6 and FFFF no-play branch", 0x12900, 0x20,
                "02A0DC677E656C18B33F7D6154E0E8356FAF58D051F5876BAF43EC421EEFA44F"),
            new(CodeEvidenceKind,
                "first non-positional consumer; alias target only and no cue-field array access",
                0x11D20, 0x1B8,
                "E7D552ADE5257756858D31C9C9C73CAC7484A0811D6F4B6684C50B9060263BCF"),
            new(CodeEvidenceKind,
                "second non-positional consumer; alias target only and no cue-field array access",
                0x11ED8, 0x1B8,
                "45083306E73B38BAAF7E1F9C45703C7ADD7B9159A10DE32E7E17FBABC3D3BBFD"),
            new(CodeEvidenceKind,
                "first positional consumer falloff load and live outer-bound branch",
                0x12238, 0x5C,
                "B8F4B2E69DC09A767C43FF9EBCE8998DA86DDA4B521554C636DCBAD7031263EB"),
            new(CodeEvidenceKind,
                "second positional consumer falloff load from runtime record word two",
                0x1241C, 0x40,
                "72F63A98E74F796CA5ECF5F8C69BA14E8E9882C62F8B878BD695F604C74D5A20"),
            new(CodeEvidenceKind,
                "positional distance attenuation helper",
                0x92DE8, 0x234,
                "6F28306D1B97D768784F15101D921B9693FD5494E8A92156B659C3FE26EF26CC"),
            new(CodeEvidenceKind,
                "compiled target bit 0x8000 live-state remap helper",
                0x126C4, 0x74,
                "7517D64E80D528F2C53D3D1731DF19E95FEA7CE36BCC8C7E7D28660E8C3837E9"),
            new(DataEvidenceKind,
                "compiled target bit 0x8000 remap jump table",
                0x3D8, 0xB4,
                "317C1000D2947411AF6F525270210342FB1BD5AE2FBAEDC11184DDCB7C9270F7")
        ];

    private static IReadOnlyDictionary<uint, N64CompiledSfxDynamicTargetRule>
        BuildDynamicTargetRules(
            string selectorBasis,
            IReadOnlyList<(uint CompiledTargetRaw, uint AlternateTargetRaw)> mappings)
    {
        return mappings.ToDictionary(
                static mapping => mapping.CompiledTargetRaw,
                mapping => new N64CompiledSfxDynamicTargetRule(
                    mapping.CompiledTargetRaw,
                    selectorBasis,
                    [
                        new N64CompiledSfxDynamicAliasCase(
                            $"{selectorBasis} == 0",
                            mapping.CompiledTargetRaw & ~ThpsStateDependentTargetFlagsMask),
                        new N64CompiledSfxDynamicAliasCase(
                            $"{selectorBasis} != 0",
                            mapping.AlternateTargetRaw)
                    ]))
            .ToFrozenDictionary();
    }

    public static bool TryResolve(
        ReadOnlySpan<byte> bootData,
        int effectCount,
        out N64CompiledSfxAliasMap? map)
    {
        var bootSha256 = Convert.ToHexString(SHA256.HashData(bootData));
        switch (bootSha256)
        {
            case N64SoundToolsRuntimeProfileResolver.Thps2BootSha256:
                map = ResolveForEvidence(
                    bootData,
                    "Tony Hawk's Pro Skater 2 (USA, final)",
                    bootSha256,
                    Thps2LookupRoutineOffset,
                    Thps2LookupRoutineLength,
                    Thps2LookupRoutineSha256,
                    Thps2TableOffset,
                    Thps2MaximumAliasInclusive,
                    Thps2TableSha256,
                    Thps2EffectCount,
                    effectCount,
                    Thps2DynamicOverrides,
                    NoContextualResolutions,
                    Thps2PinnedEvidenceRanges,
                    Thps2CueOwnerLayout,
                    routingFlagsMask: ThpsRoutingFlagsMask,
                    stateDependentTargetFlagsMask: ThpsStateDependentTargetFlagsMask,
                    dynamicTargetRules: Thps2DynamicTargets);
                return true;
            case N64SoundToolsRuntimeProfileResolver.Thps3BootSha256:
                map = ResolveForEvidence(
                    bootData,
                    "Tony Hawk's Pro Skater 3 (USA, final)",
                    bootSha256,
                    Thps3LookupRoutineOffset,
                    Thps3LookupRoutineLength,
                    Thps3LookupRoutineSha256,
                    Thps3TableOffset,
                    Thps3MaximumAliasInclusive,
                    Thps3TableSha256,
                    Thps3EffectCount,
                    effectCount,
                    NoDynamicOverrides,
                    pinnedEvidenceRanges: Thps3PinnedEvidenceRanges,
                    routingFlagsMask: ThpsRoutingFlagsMask,
                    stateDependentTargetFlagsMask: ThpsStateDependentTargetFlagsMask,
                    dynamicTargetRules: Thps3DynamicTargets);
                return true;
            case N64SoundToolsRuntimeProfileResolver.SpiderManBootSha256:
                map = ResolvePackedForEvidence(
                    bootData,
                    "Spider-Man (USA, final)",
                    bootSha256,
                    SpiderManLookupRoutineOffset,
                    SpiderManLookupRoutineLength,
                    SpiderManLookupRoutineSha256,
                    SpiderManTableOffset,
                    SpiderManMaximumAliasInclusive,
                    SpiderManTableSha256,
                    SpiderManEffectCount,
                    effectCount,
                    sizeof(uint),
                    uint.MaxValue,
                    SpiderManExplicitNoTargetRaw,
                    SpiderManEffectIndexMask,
                    SpiderManRoutingFlagsMask,
                    SpiderManAllowedRoutingFlags,
                    SpiderManPinnedEvidenceRanges,
                    NoContextualResolutions,
                    NoDynamicOverrides);
                return true;
            default:
                map = null;
                return false;
        }
    }

    internal static N64CompiledSfxAliasMap ResolveForEvidence(
        ReadOnlySpan<byte> bootData,
        string build,
        string expectedBootSha256,
        int lookupRoutineOffset,
        int lookupRoutineLength,
        string expectedLookupRoutineSha256,
        int tableOffset,
        int maximumAliasInclusive,
        string expectedTableSha256,
        int expectedEffectCount,
        int actualEffectCount,
        IReadOnlyDictionary<uint, N64CompiledSfxDynamicAliasRule> dynamicOverrideRules,
        IReadOnlyDictionary<N64CompiledSfxCueContextKey, N64CompiledSfxCueContextResolution>?
            contextualResolutions = null,
        IReadOnlyList<N64CompiledSfxEvidenceRange>? pinnedEvidenceRanges = null,
        N64CompiledSfxCueOwnerLayout? cueOwnerLayout = null,
        uint routingFlagsMask = DefaultPackedHighBitsMask,
        uint stateDependentTargetFlagsMask = 0,
        IReadOnlyDictionary<uint, N64CompiledSfxDynamicTargetRule>? dynamicTargetRules = null) =>
        ResolvePackedForEvidence(
            bootData,
            build,
            expectedBootSha256,
            lookupRoutineOffset,
            lookupRoutineLength,
            expectedLookupRoutineSha256,
            tableOffset,
            maximumAliasInclusive,
            expectedTableSha256,
            expectedEffectCount,
            actualEffectCount,
            sizeof(ushort),
            ushort.MaxValue,
            ushort.MaxValue,
            EffectIndexMask,
            routingFlagsMask,
            allowedRoutingFlagsRaw: null,
            pinnedEvidenceRanges: pinnedEvidenceRanges ?? [],
            contextualResolutions: contextualResolutions ?? NoContextualResolutions,
            dynamicOverrideRules: dynamicOverrideRules,
            cueOwnerLayout: cueOwnerLayout,
            stateDependentTargetFlagsMask: stateDependentTargetFlagsMask,
            dynamicTargetRules: dynamicTargetRules);

    internal static N64CompiledSfxAliasMap ResolvePackedForEvidence(
        ReadOnlySpan<byte> bootData,
        string build,
        string expectedBootSha256,
        int lookupRoutineOffset,
        int lookupRoutineLength,
        string expectedLookupRoutineSha256,
        int tableOffset,
        int maximumAliasInclusive,
        string expectedTableSha256,
        int expectedEffectCount,
        int actualEffectCount,
        int tableEntrySize,
        uint cueAliasMask,
        uint explicitNoTargetRaw,
        uint effectIndexMask,
        uint routingFlagsMask,
        IReadOnlySet<uint>? allowedRoutingFlagsRaw,
        IReadOnlyList<N64CompiledSfxEvidenceRange> pinnedEvidenceRanges,
        IReadOnlyDictionary<N64CompiledSfxCueContextKey, N64CompiledSfxCueContextResolution>
            contextualResolutions,
        IReadOnlyDictionary<uint, N64CompiledSfxDynamicAliasRule> dynamicOverrideRules,
        N64CompiledSfxCueOwnerLayout? cueOwnerLayout = null,
        uint stateDependentTargetFlagsMask = 0,
        IReadOnlyDictionary<uint, N64CompiledSfxDynamicTargetRule>? dynamicTargetRules = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(build);
        ArgumentException.ThrowIfNullOrWhiteSpace(expectedBootSha256);
        ArgumentException.ThrowIfNullOrWhiteSpace(expectedLookupRoutineSha256);
        ArgumentException.ThrowIfNullOrWhiteSpace(expectedTableSha256);
        ArgumentNullException.ThrowIfNull(pinnedEvidenceRanges);
        ArgumentNullException.ThrowIfNull(contextualResolutions);
        ArgumentNullException.ThrowIfNull(dynamicOverrideRules);
        dynamicTargetRules ??= NoDynamicTargets;
        ArgumentOutOfRangeException.ThrowIfNegative(lookupRoutineOffset);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(lookupRoutineLength);
        ArgumentOutOfRangeException.ThrowIfNegative(tableOffset);
        ArgumentOutOfRangeException.ThrowIfNegative(maximumAliasInclusive);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(expectedEffectCount);
        Require(tableEntrySize is sizeof(ushort) or sizeof(uint),
            "compiled SFX alias table entry size must be 2 or 4 bytes");
        Require(cueAliasMask is ushort.MaxValue or uint.MaxValue,
            "compiled SFX cue alias mask must select the low 16 or all 32 bits");
        Require((uint)maximumAliasInclusive <= cueAliasMask,
            "compiled SFX cue alias mask excludes part of the pinned table range");
        Require(effectIndexMask != 0, "compiled SFX alias effect-index mask is empty");
        Require((effectIndexMask & routingFlagsMask) == 0,
            "compiled SFX alias effect and routing masks overlap");
        Require((effectIndexMask & stateDependentTargetFlagsMask) == 0,
            "compiled SFX alias effect and state-dependent target masks overlap");
        Require((routingFlagsMask & stateDependentTargetFlagsMask) == 0,
            "compiled SFX alias routing and state-dependent target masks overlap");
        Require((stateDependentTargetFlagsMask == 0) == (dynamicTargetRules.Count == 0),
            "compiled SFX alias state-dependent target mask and rule set disagree");
        if (allowedRoutingFlagsRaw != null)
        {
            Require(allowedRoutingFlagsRaw.Count != 0,
                "compiled SFX alias allowed-routing set is empty");
            Require(allowedRoutingFlagsRaw.All(value => (value & ~routingFlagsMask) == 0),
                "compiled SFX alias allowed-routing value lies outside its mask");
        }

        var actualBootSha256 = Convert.ToHexString(SHA256.HashData(bootData));
        Require(StringComparer.Ordinal.Equals(actualBootSha256, expectedBootSha256),
            $"compiled SFX alias map boot SHA-256 is {actualBootSha256}, expected {expectedBootSha256}");
        Require(actualEffectCount == expectedEffectCount,
            $"compiled SFX alias map expects {expectedEffectCount} BFX effects, found {actualEffectCount}");

        var lookupEnd = checked((long)lookupRoutineOffset + lookupRoutineLength);
        Require(lookupEnd <= bootData.Length,
            "compiled SFX alias lookup routine is truncated");
        var actualLookupHash = Convert.ToHexString(SHA256.HashData(
            bootData.Slice(lookupRoutineOffset, lookupRoutineLength)));
        Require(StringComparer.Ordinal.Equals(actualLookupHash, expectedLookupRoutineSha256),
            $"compiled SFX alias lookup routine SHA-256 is {actualLookupHash}, " +
            $"expected {expectedLookupRoutineSha256}");

        var frozenEvidenceRanges = new N64CompiledSfxEvidenceRange[pinnedEvidenceRanges.Count];
        for (var index = 0; index < frozenEvidenceRanges.Length; index++)
        {
            frozenEvidenceRanges[index] = ValidateEvidenceRange(
                bootData,
                pinnedEvidenceRanges[index]);
        }

        var entryCount = checked(maximumAliasInclusive + 1);
        var tableLength = checked(entryCount * tableEntrySize);
        var tableEnd = checked((long)tableOffset + tableLength);
        Require(tableEnd <= bootData.Length, "compiled SFX alias table is truncated");
        var tableData = bootData.Slice(tableOffset, tableLength);
        var actualTableHash = Convert.ToHexString(SHA256.HashData(tableData));
        Require(StringComparer.Ordinal.Equals(actualTableHash, expectedTableSha256),
            $"compiled SFX alias table SHA-256 is {actualTableHash}, expected {expectedTableSha256}");

        Require(dynamicOverrideRules.Keys.All(alias => alias <= (uint)maximumAliasInclusive),
            "compiled SFX dynamic override alias is outside the pinned table range");
        foreach (var (alias, rule) in dynamicOverrideRules)
        {
            ValidateDynamicRule(
                alias,
                rule,
                explicitNoTargetRaw,
                effectIndexMask,
                routingFlagsMask,
                allowedRoutingFlagsRaw,
                actualEffectCount,
                stateDependentTargetFlagsMask);
        }

        var frozenDynamicRules = dynamicOverrideRules
            .ToDictionary(
                static pair => pair.Key,
                static pair => pair.Value with { Cases = pair.Value.Cases.ToArray() })
            .ToFrozenDictionary();

        foreach (var (compiledTargetRaw, rule) in dynamicTargetRules)
        {
            ValidateDynamicTargetRule(
                compiledTargetRaw,
                rule,
                explicitNoTargetRaw,
                effectIndexMask,
                routingFlagsMask,
                stateDependentTargetFlagsMask,
                allowedRoutingFlagsRaw,
                actualEffectCount);
        }

        var frozenDynamicTargetRules = dynamicTargetRules
            .ToDictionary(
                static pair => pair.Key,
                static pair => pair.Value with { Cases = pair.Value.Cases.ToArray() })
            .ToFrozenDictionary();

        Require(contextualResolutions.Count == 0 || cueOwnerLayout != null,
            "compiled SFX contextual resolutions have no structured owner layout");
        if (cueOwnerLayout != null)
            ValidateCueOwnerLayout(bootData, cueOwnerLayout);

        foreach (var (key, contextual) in contextualResolutions)
        {
            Require(StringComparer.Ordinal.Equals(key.Source, contextual.Source) &&
                    StringComparer.Ordinal.Equals(key.BankSha256, contextual.BankSha256) &&
                    key.Alias == contextual.Alias,
                "compiled SFX contextual resolution key does not match its value");
            Require(!string.IsNullOrWhiteSpace(contextual.Source),
                "compiled SFX contextual resolution has no source");
            Require(contextual.BankSha256.Length == 64 &&
                    contextual.BankSha256.All(Uri.IsHexDigit) &&
                    StringComparer.Ordinal.Equals(
                        contextual.BankSha256,
                        contextual.BankSha256.ToUpperInvariant()),
                $"compiled SFX contextual alias {contextual.Alias} has an invalid bank SHA-256");
            Require(!string.IsNullOrWhiteSpace(contextual.ResolutionBasis),
                $"compiled SFX contextual alias {contextual.Alias} has no resolution basis");
            Require(!string.IsNullOrWhiteSpace(contextual.OwnerStateBasis),
                $"compiled SFX contextual alias {contextual.Alias} has no owner state basis");
            ValidateContextOwner(bootData, cueOwnerLayout!, contextual);
            Require(contextual.Alias <= (uint)maximumAliasInclusive,
                "compiled SFX contextual alias is outside the pinned table range");
            Require(frozenDynamicRules.ContainsKey(contextual.Alias),
                $"compiled SFX contextual alias {contextual.Alias} does not specialize a state branch");
            Require(contextual.CompiledTargetRaw.HasValue ^ (contextual.StateDependentRule != null),
                $"compiled SFX contextual alias {contextual.Alias} must have exactly one outcome kind");
            var globalTargets = frozenDynamicRules[contextual.Alias].Cases
                .Where(static item => item.CompiledTargetRaw.HasValue)
                .Select(static item => item.CompiledTargetRaw!.Value)
                .ToHashSet();
            if (contextual.CompiledTargetRaw is { } contextualTarget)
            {
                ValidateTarget(
                    contextualTarget,
                    explicitNoTargetRaw,
                    effectIndexMask,
                    routingFlagsMask,
                    allowedRoutingFlagsRaw,
                    actualEffectCount,
                    $"compiled SFX contextual alias {contextual.Alias}",
                    stateDependentTargetFlagsMask);
                Require(globalTargets.Contains(contextualTarget),
                    $"compiled SFX contextual alias {contextual.Alias} target is absent from its global branch");
            }
            else
            {
                ValidateDynamicRule(
                    contextual.Alias,
                    contextual.StateDependentRule!,
                    explicitNoTargetRaw,
                    effectIndexMask,
                    routingFlagsMask,
                    allowedRoutingFlagsRaw,
                    actualEffectCount,
                    stateDependentTargetFlagsMask);
                Require(contextual.StateDependentRule!.Cases
                        .Where(static item => item.CompiledTargetRaw.HasValue)
                        .All(item => globalTargets.Contains(item.CompiledTargetRaw!.Value)),
                    $"compiled SFX contextual alias {contextual.Alias} rule has a target absent from its global branch");
            }
        }

        var frozenContextualResolutions = contextualResolutions
            .ToDictionary(
                static pair => pair.Key,
                static pair => pair.Value with
                {
                    StateDependentRule = pair.Value.StateDependentRule is { } rule
                        ? rule with { Cases = rule.Cases.ToArray() }
                        : null
                })
            .ToFrozenDictionary();
        var entries = new uint[entryCount];
        for (var index = 0; index < entries.Length; index++)
        {
            var entry = tableData[(index * tableEntrySize)..];
            var raw = tableEntrySize == sizeof(ushort)
                ? BinaryPrimitives.ReadUInt16BigEndian(entry)
                : BinaryPrimitives.ReadUInt32BigEndian(entry);
            if (!frozenDynamicRules.ContainsKey((uint)index))
            {
                ValidateTarget(
                    raw,
                    explicitNoTargetRaw,
                    effectIndexMask,
                    routingFlagsMask,
                    allowedRoutingFlagsRaw,
                    actualEffectCount,
                    $"compiled SFX alias {index}",
                    stateDependentTargetFlagsMask);
            }
            entries[index] = raw;
        }

        var referencedDynamicTargets = entries
            .Where((raw, index) =>
                !frozenDynamicRules.ContainsKey((uint)index) &&
                raw != explicitNoTargetRaw &&
                (raw & stateDependentTargetFlagsMask) != 0)
            .Concat(frozenDynamicRules.Values
                .SelectMany(static rule => rule.Cases)
                .Where(static item => item.CompiledTargetRaw.HasValue)
                .Select(static item => item.CompiledTargetRaw!.Value)
                .Where(raw =>
                    raw != explicitNoTargetRaw &&
                    (raw & stateDependentTargetFlagsMask) != 0))
            .ToHashSet();
        Require(referencedDynamicTargets.SetEquals(frozenDynamicTargetRules.Keys),
            "compiled SFX state-dependent target rules do not exactly cover referenced flagged targets");

        return new N64CompiledSfxAliasMap(
            build,
            actualBootSha256,
            lookupRoutineOffset,
            lookupRoutineLength,
            actualLookupHash,
            tableOffset,
            actualTableHash,
            maximumAliasInclusive,
            actualEffectCount,
            tableEntrySize,
            cueAliasMask,
            explicitNoTargetRaw,
            effectIndexMask,
            routingFlagsMask,
            stateDependentTargetFlagsMask,
            allowedRoutingFlagsRaw?.ToFrozenSet(),
            frozenEvidenceRanges,
            cueOwnerLayout,
            frozenContextualResolutions,
            frozenDynamicRules,
            frozenDynamicTargetRules,
            entries);
    }

    private static N64CompiledSfxEvidenceRange ValidateEvidenceRange(
        ReadOnlySpan<byte> bootData,
        N64CompiledSfxEvidenceRange evidence)
    {
        Require(evidence.Kind is CodeEvidenceKind or DataEvidenceKind,
            $"compiled SFX alias evidence '{evidence.Purpose}' has unknown kind '{evidence.Kind}'");
        ArgumentException.ThrowIfNullOrWhiteSpace(evidence.Purpose);
        ArgumentException.ThrowIfNullOrWhiteSpace(evidence.Sha256);
        ArgumentOutOfRangeException.ThrowIfNegative(evidence.Offset);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(evidence.Length);
        var end = checked((long)evidence.Offset + evidence.Length);
        Require(end <= bootData.Length,
            $"compiled SFX alias evidence '{evidence.Purpose}' is truncated");
        var actualHash = Convert.ToHexString(SHA256.HashData(
            bootData.Slice(evidence.Offset, evidence.Length)));
        Require(StringComparer.Ordinal.Equals(actualHash, evidence.Sha256),
            $"compiled SFX alias evidence '{evidence.Purpose}' SHA-256 is {actualHash}, " +
            $"expected {evidence.Sha256}");
        return evidence;
    }

    private static void ValidateCueOwnerLayout(
        ReadOnlySpan<byte> bootData,
        N64CompiledSfxCueOwnerLayout layout)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(layout.DescriptorTableOffset);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(layout.DescriptorEntryStride);
        Require(layout.DescriptorEntryStride >= sizeof(ushort),
            "compiled SFX owner descriptor stride is smaller than its selector");
        Require(layout.OwnerIndexRamAddress != 0 && layout.DescriptorTableRamAddress != 0,
            "compiled SFX owner layout has a zero runtime address");
        Require(checked((long)layout.DescriptorTableOffset + sizeof(ushort)) <= bootData.Length,
            "compiled SFX owner descriptor table is truncated");
        var activeFields = new object?[]
        {
            layout.ActiveRecordBaseRamAddress,
            layout.ActiveRecordStride,
            layout.ActiveRecordFieldOffset
        };
        Require(activeFields.All(static value => value != null) ||
                activeFields.All(static value => value == null),
            "compiled SFX owner active-record layout is incomplete");
        if (layout.ActiveRecordStride is { } activeStride)
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(activeStride);
            ArgumentOutOfRangeException.ThrowIfNegative(layout.ActiveRecordFieldOffset!.Value);
        }
    }

    private static void ValidateContextOwner(
        ReadOnlySpan<byte> bootData,
        N64CompiledSfxCueOwnerLayout layout,
        N64CompiledSfxCueContextResolution contextual)
    {
        var descriptorOffset = checked(
            (long)layout.DescriptorTableOffset +
            (long)contextual.OwnerLevelIndex * layout.DescriptorEntryStride);
        Require(descriptorOffset + sizeof(ushort) <= bootData.Length,
            $"compiled SFX contextual alias {contextual.Alias} owner descriptor is truncated");
        var actualSelector = BinaryPrimitives.ReadUInt16BigEndian(
            bootData.Slice(checked((int)descriptorOffset), sizeof(ushort)));
        Require(actualSelector == contextual.OwnerSelector,
            $"compiled SFX contextual alias {contextual.Alias} owner selector is " +
            $"0x{actualSelector:X4}, expected 0x{contextual.OwnerSelector:X4}");

        var expectedBasis =
            $"u32@{layout.OwnerIndexRamAddress:X8} == {contextual.OwnerLevelIndex} and " +
            $"u16@({layout.DescriptorTableRamAddress:X8} + {contextual.OwnerLevelIndex} * " +
            $"{layout.DescriptorEntryStride}) == 0x{contextual.OwnerSelector:X4}";
        Require(StringComparer.Ordinal.Equals(contextual.OwnerStateBasis, expectedBasis),
            $"compiled SFX contextual alias {contextual.Alias} owner state basis does not match " +
            "its structured owner fields");

        if (contextual.ActiveStateAddress is not { } activeStateAddress)
            return;

        Require(layout.ActiveRecordBaseRamAddress.HasValue,
            $"compiled SFX contextual alias {contextual.Alias} has an active-state address " +
            "without an active-record layout");
        var expectedActiveStateAddress = checked(
            (ulong)layout.ActiveRecordBaseRamAddress!.Value +
            (ulong)contextual.OwnerLevelIndex * checked((uint)layout.ActiveRecordStride!.Value) +
            checked((uint)layout.ActiveRecordFieldOffset!.Value));
        Require(expectedActiveStateAddress <= uint.MaxValue &&
                activeStateAddress == (uint)expectedActiveStateAddress,
            $"compiled SFX contextual alias {contextual.Alias} active-state address does not " +
            "match its owner index");
    }

    private static void ValidateTarget(
        uint raw,
        uint explicitNoTargetRaw,
        uint effectIndexMask,
        uint routingFlagsMask,
        IReadOnlySet<uint>? allowedRoutingFlagsRaw,
        int effectCount,
        string context,
        uint stateDependentTargetFlagsMask = 0)
    {
        if (raw == explicitNoTargetRaw)
            return;

        var routingFlags = raw & routingFlagsMask;
        Require((raw & ~(effectIndexMask | routingFlagsMask |
                         stateDependentTargetFlagsMask)) == 0,
            $"{context} target 0x{raw:X8} has bits outside its pinned encoding");
        Require(allowedRoutingFlagsRaw == null || allowedRoutingFlagsRaw.Contains(routingFlags),
            $"{context} target 0x{raw:X8} has unsupported routing flags 0x{routingFlags:X8}");
        var effectIndex = raw & effectIndexMask;
        Require(effectIndex < checked((uint)effectCount),
            $"{context} targets out-of-range BFX effect {effectIndex}");
    }

    private static void ValidateDynamicRule(
        uint alias,
        N64CompiledSfxDynamicAliasRule rule,
        uint explicitNoTargetRaw,
        uint effectIndexMask,
        uint routingFlagsMask,
        IReadOnlySet<uint>? allowedRoutingFlagsRaw,
        int effectCount,
        uint stateDependentTargetFlagsMask = 0)
    {
        Require(rule.Alias == alias,
            $"compiled SFX dynamic rule key {alias} does not match rule alias {rule.Alias}");
        Require(!string.IsNullOrWhiteSpace(rule.SelectorBasis),
            $"compiled SFX dynamic alias {alias} has no selector basis");
        Require(rule.Cases.Count != 0,
            $"compiled SFX dynamic alias {alias} has no state cases");
        Require(rule.Cases.All(static item => !string.IsNullOrWhiteSpace(item.Condition)),
            $"compiled SFX dynamic alias {alias} has a blank case condition");
        Require(rule.Cases.Select(static item => item.Condition).Distinct(StringComparer.Ordinal).Count()
                == rule.Cases.Count,
            $"compiled SFX dynamic alias {alias} repeats a case condition");
        foreach (var item in rule.Cases)
        {
            if (item.CompiledTargetRaw is not { } target)
                continue;
            ValidateTarget(
                target,
                explicitNoTargetRaw,
                effectIndexMask,
                routingFlagsMask,
                allowedRoutingFlagsRaw,
                effectCount,
                $"compiled SFX dynamic alias {alias}",
                stateDependentTargetFlagsMask);
        }
    }

    private static void ValidateDynamicTargetRule(
        uint compiledTargetRaw,
        N64CompiledSfxDynamicTargetRule rule,
        uint explicitNoTargetRaw,
        uint effectIndexMask,
        uint routingFlagsMask,
        uint stateDependentTargetFlagsMask,
        IReadOnlySet<uint>? allowedRoutingFlagsRaw,
        int effectCount)
    {
        Require(rule.CompiledTargetRaw == compiledTargetRaw,
            $"compiled SFX dynamic target rule key 0x{compiledTargetRaw:X8} does not " +
            $"match rule target 0x{rule.CompiledTargetRaw:X8}");
        Require(compiledTargetRaw != explicitNoTargetRaw &&
                (compiledTargetRaw & stateDependentTargetFlagsMask) != 0,
            $"compiled SFX dynamic target rule 0x{compiledTargetRaw:X8} has no state flag");
        Require(!string.IsNullOrWhiteSpace(rule.SelectorBasis),
            $"compiled SFX dynamic target 0x{compiledTargetRaw:X8} has no selector basis");
        Require(rule.Cases.Count != 0,
            $"compiled SFX dynamic target 0x{compiledTargetRaw:X8} has no state cases");
        Require(rule.Cases.All(static item =>
                !string.IsNullOrWhiteSpace(item.Condition) && item.CompiledTargetRaw.HasValue),
            $"compiled SFX dynamic target 0x{compiledTargetRaw:X8} has an incomplete state case");
        Require(rule.Cases.Select(static item => item.Condition)
                    .Distinct(StringComparer.Ordinal).Count() == rule.Cases.Count,
            $"compiled SFX dynamic target 0x{compiledTargetRaw:X8} repeats a case condition");
        ValidateTarget(
            compiledTargetRaw,
            explicitNoTargetRaw,
            effectIndexMask,
            routingFlagsMask,
            allowedRoutingFlagsRaw,
            effectCount,
            $"compiled SFX dynamic target rule 0x{compiledTargetRaw:X8}",
            stateDependentTargetFlagsMask);
        foreach (var item in rule.Cases)
        {
            var target = item.CompiledTargetRaw!.Value;
            Require(target == explicitNoTargetRaw ||
                    (target & stateDependentTargetFlagsMask) == 0,
                $"compiled SFX dynamic target 0x{compiledTargetRaw:X8} nests a state flag");
            ValidateTarget(
                target,
                explicitNoTargetRaw,
                effectIndexMask,
                routingFlagsMask,
                allowedRoutingFlagsRaw,
                effectCount,
                $"compiled SFX dynamic target 0x{compiledTargetRaw:X8} case");
        }
    }

    private static void Require(bool condition, string message)
    {
        if (!condition)
            throw new InvalidDataException(message);
    }
}
