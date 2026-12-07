namespace NeversoftMultitool.Core.Formats.Trg;

internal static class TrgCommandMetadata
{
    internal static readonly Dictionary<int, string> CommandNames = new()
    {
        [2] = "SetCheatRestarts",
        [3] = "SendPulse",
        [4] = "SendActivate",
        [5] = "SendSuspend",
        [10] = "SendSignal",
        [11] = "SendKill",
        [12] = "SendKillLoudly",
        [13] = "SendVisible",
        [0x66] = "WaterEffectOn",
        [0x67] = "WaterEffectOff",
        [0x68] = "SetFoggingParams",
        [0x69] = "PlaySound",
        [0x6A] = "StopSound",
        [0x6E] = "ClearAllPSXs",
        [0x7E] = "SpoolIn",
        [0x7F] = "SpoolOut",
        [0x80] = "SpoolEnv",
        [0x81] = "SpoolLock",
        [0x82] = "SetCamAngle",
        [0x83] = "BackgroundOn",
        [0x84] = "BackgroundOff",
        [0x85] = "KillEverythingInBox",
        [0x86] = "SetInitialPulses",
        [0x87] = "SetCamDistXZ",
        [0x88] = "AllowXA",
        [0x89] = "DisallowXA",
        [0x8A] = "SeekXA",
        [0x8B] = "PlayXA",
        [0x8C] = "SetRestart",
        [0x8D] = "SetVisibilityInBox",
        [0x8E] = "SetObjFile",
        [0x8F] = "SetCamDistY",
        [0x90] = "SetCamOffsetX",
        [0x91] = "SetCamOffsetY",
        [0x92] = "SetCamOffsetZ",
        [0x93] = "SetGameLevel",
        [0x94] = "IfPulseCount",
        [0x95] = "Endif",
        [0x96] = "MIDIChannelMute",
        [0x97] = "SetDualBufferSize",
        [0x98] = "KillBruce",
        [0x99] = "SetCamColijSide",
        [0x9A] = "SetCamColijBack",
        [0x9B] = "MIDIFadeIn",
        [0x9C] = "MIDIFadeOut",
        [0x9D] = "SetReverbType",
        [0x9E] = "EndLevel",
        [0x9F] = "SpoolMidi",
        [0xA0] = "SetCamMode",
        [0xA1] = "SetComplexMode",
        [0xA2] = "ClearAllCodeModules",
        [0xA3] = "IgnoreBruceInput",
        [0xA4] = "SetCamColijAngleSide",
        [0xA5] = "SetCamColijAngleBack",
        [0xA6] = "SetOTPushback",
        [0xA7] = "SetCamZoom",
        [0xA8] = "SetCamPitchDamp",
        [0xA9] = "SetOTPushback2",
        [0xAA] = "SetSuspendDistance",
        [0xAB] = "BackgroundCreate",
        [0xAC] = "SetCamYDamp",
        [0xAD] = "SetCamFocusEqualsTripod",
        [0xAE] = "SetDropDamageOn",
        [0xAF] = "SetDropDamageOff",
        [0xB0] = "SetRestart2",
        [0xB1] = "IgnoreBruceInputFreeze",
        [0xB2] = "SetRestart2Player",
        [0xB4] = "SetSpideyCamValue",
        [0xB5] = "LoadNewTrg",
        [0xB6] = "SetSpideyRGB",
        [0xB7] = "SetSpideyLookAroundCamValue",
        [0xB8] = "SetSpideyShadowRGB",
        [0xBA] = "SetCamFixedPos",
        [0xBB] = "SetCamAngleLock",
        [0xBC] = "SetCamFixedFocus",
        [0xBD] = "SpoolCodeModule",
        [0xBE] = "RunCinema",
        [0xBF] = "SetVisibilityByName",
        [0xC0] = "SetBaddyVisibilityInBox",
        [0xC1] = "SetObjectVisibilityInBox",
        [0xC2] = "SendPushback",
        [0xC3] = "WideScreen",
        [0xC4] = "BuzzSpideySense",
        [0xC5] = "SetMotionAngleOffset",
        [0xC6] = "TextMessage",
        [0xC7] = "CutSceneScript",
        [0xC8] = "SetFadeColor",
        [0xC9] = "GapPolyHit",
        [0xCA] = "SetSkyColor",
        [0xCB] = "SetCareerFlag",
        [0xCC] = "IfCareerFlag",
        [0xD1] = "SetVisibilityInBoxSM",
        [0xD9] = "AllowCamLOSCheck",
        [0xDA] = "ClearTextMessages",
        [0xDB] = "ClearTextBoxes",
        [0xDC] = "VenomEnterWaitState",
        [0xDD] = "VenomExitWaitState",
        [0xDE] = "CutSceneSkipAllow",
        [0xDF] = "SetSpideyFootStepBank",
        [0x12C] = "AllowSpeedup",
        [0x12D] = "DisallowSpeedup",
        [0x12E] = "EndLevelNode",
        [0x12F] = "FadePalettesUp",
        [0x130] = "FadePalettesDown",
        [0x131] = "KillEverything"
    };

    /// <summary>
    ///     Argument layouts every executable agrees on. Sizes come from the
    ///     ExecuteCommandList and SkipCommand routines of the THPS2 prototype
    ///     source, the THPS1 to THPS4 executables and the Spider-Man final
    ///     executable (its ExecuteCommandList jump table). Opcodes only Spider-Man
    ///     reads, such as 0xB6 to 0xD8, live here because no THPS executable gives
    ///     them another size. An opcode missing from every table is read as taking
    ///     no arguments.
    /// </summary>
    internal static readonly Dictionary<int, TrgCommandLayout> CommandLayouts = CreateCommandLayouts();

    /// <summary>
    ///     Spider-Man (TRG v2.1) sizes where its executables differ from THPS:
    ///     PlayXA reads three words, MIDIChannelMute none, and the 0xCD, 0x12D and
    ///     0x12E handlers read none, none and one. Every Spider-Man executable reads
    ///     both SetVisibilityInBox flags.
    /// </summary>
    internal static readonly Dictionary<int, TrgCommandLayout> SpiderManCommandLayouts = new()
    {
        [0x8B] = TrgCommandLayout.Words(3),
        [0x96] = TrgCommandLayout.Words(0),
        [0xCD] = TrgCommandLayout.Words(0),
        [0x12D] = TrgCommandLayout.Words(0),
        [0x12E] = TrgCommandLayout.Words(1),
        [0x8D] = TrgCommandLayout.Of(TrgCommandArgumentKind.VisibilityAndBoxes)
    };

    /// <summary>
    ///     THPS and Apocalypse (TRG v2.0) sizes where their executables differ from
    ///     Spider-Man: PlayXA reads two words and MIDIChannelMute one; THPS2 and
    ///     later read one word for 0xCD; THPS4 reads one word for 0x12D and none
    ///     for 0x12E.
    /// </summary>
    internal static readonly Dictionary<int, TrgCommandLayout> ThpsCommandLayouts = new()
    {
        [0x8B] = TrgCommandLayout.Words(2),
        [0x96] = TrgCommandLayout.Words(1),
        [0xCD] = TrgCommandLayout.Words(1),
        [0x12D] = TrgCommandLayout.Words(1),
        [0x12E] = TrgCommandLayout.Words(0)
    };

    /// <summary>
    ///     Sizes for the game-specific opcodes when the caller cannot say which
    ///     executable family reads the file. They are the sizes this decoder used
    ///     before the families were told apart (0xCD stays unsized), so such a
    ///     caller reads those five opcodes exactly as it did before.
    /// </summary>
    internal static readonly Dictionary<int, TrgCommandLayout> UndialectedCommandLayouts = new()
    {
        [0x8B] = TrgCommandLayout.Words(2),
        [0x96] = TrgCommandLayout.Words(1),
        [0x12D] = TrgCommandLayout.Words(0),
        [0x12E] = TrgCommandLayout.Words(1)
    };

    internal static readonly Dictionary<int, string> ScriptOpNames = new()
    {
        [0x2100] = "V_HEALTH",
        [0x2101] = "V_DAMAGE",
        [0x2114] = "V_VARIABLE_0",
        [0x2115] = "V_VARIABLE_1",
        [0x2120] = "V_REGISTER",
        [0x2121] = "V_HEIGHT",
        [0x2122] = "V_TIMER",
        [0x2123] = "V_APPLY_GRAVITY",
        [0x2124] = "V_MODEL_INDEX",
        [0x2125] = "V_ATTRIBUTE",
        [0x2127] = "V_ANGULAR_VELOCITY",
        [0x2128] = "V_ANGULAR_ACCELERATION",
        [0x2129] = "V_RANDOM",
        [0x212A] = "V_MY_NODE",
        [0x212B] = "V_LINKED_NODE",
        [0x212C] = "V_INPUT_SIGNAL",
        [0x212D] = "V_FACING",
        [0x212E] = "V_COUNTER",
        [0x212F] = "V_MODEL_CHECKSUM",
        [0x2131] = "V_GRAVITY_FLAG",
        [0x2132] = "V_BRUCE_XZ_DIST",
        [0x2133] = "V_LINE_OF_SIGHT",
        [0x2134] = "V_VELOCITY",
        [0x2135] = "V_CHECKSUM_2",
        [0x2136] = "V_FMV_FRAME",
        [0x2137] = "V_ANGLES",
        [0x2140] = "V_POS_X",
        [0x2141] = "V_POS_Y",
        [0x2142] = "V_POS_Z",
        [0x2150] = "V_PLAYER_X",
        [0x2151] = "V_PLAYER_Y",
        [0x2152] = "V_PLAYER_Z",
        [0x2200] = "V_COLLISION_COUNT",
        [0x4100] = "C_DONE",
        [0x4101] = "C_GOTO",
        [0x4102] = "C_GOTO_BREAK",
        [0x4104] = "C_LABEL",
        [0x4105] = "C_READ_LABELS",
        [0x4106] = "C_MOVE_TO_POSITION",
        [0x4107] = "C_STOP",
        [0x4110] = "C_ADD",
        [0x4112] = "C_IF_GT",
        [0x4113] = "C_IF_LT",
        [0x4114] = "C_IF_EQ",
        [0x4115] = "C_IF_FLAG_SET",
        [0x4116] = "C_IF_FLAG_CLEAR",
        [0x4117] = "C_IF_WHAT_IF",
        [0x4118] = "C_IF_SPATIAL",
        [0x4119] = "C_IF_INVULNERABLE",
        [0x4120] = "C_ENDIF",
        [0x4200] = "C_LOAD_MODEL",
        [0x4201] = "C_CYCLE_ANIM",
        [0x4202] = "C_RUN_ANIM",
        [0x4203] = "C_DISPLAY_ON",
        [0x4204] = "C_DISPLAY_OFF",
        [0x4205] = "C_DIE_QUIETLY",
        [0x4220] = "C_MOVE_TO_ABSOLUTE",
        [0x4221] = "C_MOVE_TO_NODE",
        [0x4222] = "C_MOVE_RELATIVE",
        [0x4226] = "C_ZERO_VELOCITY",
        [0x4227] = "C_SET_BOUNCE_ANIM",
        [0x4240] = "C_RESET_INPUT",
        [0x4280] = "C_WAIT",
        [0x4281] = "C_WAIT_FOR_SIGNAL",
        [0x4290] = "C_PLAY_SFX",
        [0x4291] = "C_PLAY_POSITIONAL_SFX",
        [0x4292] = "C_SPARK",
        [0x4293] = "C_SET_FMV_CHECKSUM",
        [0x4294] = "C_START_FMV",
        [0x4295] = "C_NOP",
        [0x4296] = "C_MIDI_FADE_IN",
        [0x4297] = "C_MIDI_FADE_OUT",
        [0x4298] = "C_SHAKE_CAMERA",
        [0x4299] = "C_SET_FMV_TRACK",
        [0x429A] = "C_MOVE_TO_NODE_EX",
        [0x429B] = "C_SMOKEJET_ON",
        [0x429C] = "C_FLASH_SCREEN",
        [0x429D] = "C_NOP_FR",
        [0x429E] = "C_SET_WATER_LEVEL",
        [0x429F] = "C_SMOKEJET_OFF",
        [0x42A0] = "C_CREATE_POWERUP",
        [0x42A2] = "C_SET_WATER_DAMAGE",
        [0x42A6] = "C_MOVE_TO_SELF",
        [0x42B0] = "C_TEXT_MESSAGE",
        [0x42B1] = "C_SEND_PULSE_TO_LINKS",
        [0x42B2] = "C_SEND_PULSE_TO_LINKS_B",
        [0x42B3] = "C_SEND_SIGNAL_TO_NODE",
        [0x42B4] = "C_SEND_PULSE_TO_NODE",
        [0x42C0] = "C_GOALCOUNTER",
        [0x4300] = "C_WAIT_FOR_COLLISION",
        [0x4301] = "C_SHATTER",
        [0x4302] = "C_SET_ROTATION",
        [0x4303] = "C_SET_MOVE_SPEED",
        [0x4304] = "C_SCALE_ALL",
        [0x4305] = "C_SET_SOLID",
        [0x4306] = "C_SCALE_X",
        [0x4307] = "C_SCALE_Y",
        [0x4308] = "C_SCALE_Z",
        [0x4309] = "C_IS_BOUNCY",
        [0x4503] = "C_MAKE_RAIN",
        [0x4507] = "C_PLAY_LOOPING_SFX",
        [0x4508] = "C_PLAY_LOOPING_POSITIONAL_SFX",
        [0x4509] = "C_STOP_LOOPING_SFX"
    };

    /// <summary>
    ///     Looks up an opcode's layout: the family table first, then the shared one.
    /// </summary>
    internal static bool TryGetLayout(
        int opcode,
        IReadOnlyDictionary<int, TrgCommandLayout> familyLayouts,
        out TrgCommandLayout layout)
    {
        return familyLayouts.TryGetValue(opcode, out layout) || CommandLayouts.TryGetValue(opcode, out layout);
    }

    private static Dictionary<int, TrgCommandLayout> CreateCommandLayouts()
    {
        var layouts = new Dictionary<int, TrgCommandLayout>();
        Add(layouts, TrgCommandLayout.Words(0),
            3, 4, 5, 10, 11, 12, 0x66, 0x67, 0x6E, 0x81, 0x88, 0x89, 0x95, 0x98, 0x9E, 0xA2, 0xAD, 0xAF,
            0xD7, 0xD8, 0xDA, 0xDB, 0xDC, 0x12C, 0x130, 0x131);
        Add(layouts, TrgCommandLayout.Words(1),
            13, 0x69, 0x6A, 0x83, 0x84, 0x86, 0x8A, 0x93, 0x94, 0x97, 0x99, 0x9A, 0x9B, 0x9C, 0x9D,
            0xA0, 0xA1, 0xA3, 0xA4, 0xA5, 0xA6, 0xA8, 0xA9, 0xAA, 0xAC, 0xB1, 0xB9, 0xBA, 0xBB, 0xBE,
            0xC3, 0xC5, 0xCB, 0xCC, 0xCE, 0xCF, 0xD3, 0xD5, 0xD9, 0xDE, 0xDF);
        Add(layouts, TrgCommandLayout.Words(2),
            0x82, 0x87, 0x8F, 0x90, 0x91, 0x92, 0xA7, 0xAE, 0xBC, 0xC4, 0xC8, 0xCA, 0xD2, 0xD4, 0xDD,
            0x12F);
        Add(layouts, TrgCommandLayout.Words(3), 0x68, 0xB6, 0xB7, 0xB8);
        Add(layouts, TrgCommandLayout.Words(5), 0xB4, 0xD6);
        Add(layouts, TrgCommandLayout.Words(8), 0xD0);
        Add(layouts, TrgCommandLayout.Of(TrgCommandArgumentKind.String),
            0x77, 0x7E, 0x7F, 0x80, 0x8C, 0x8E, 0x9F, 0xB0, 0xB2, 0xB5, 0xBD);
        Add(layouts, TrgCommandLayout.Of(TrgCommandArgumentKind.StringAndThreeHalfwords), 0xBF, 0xC6);
        Add(layouts, TrgCommandLayout.Of(TrgCommandArgumentKind.StringList), 2);
        Add(layouts, TrgCommandLayout.Of(TrgCommandArgumentKind.ChecksumAndThreeHalfwords), 0xAB);
        Add(layouts, TrgCommandLayout.Of(TrgCommandArgumentKind.ChecksumAndInt16), 0xC9);
        Add(layouts, TrgCommandLayout.Of(TrgCommandArgumentKind.Boxes), 0x85);
        Add(layouts, TrgCommandLayout.Of(TrgCommandArgumentKind.VisibilityAndBoxesEitherGeneration), 0x8D);
        Add(layouts, TrgCommandLayout.Of(TrgCommandArgumentKind.VisibilityAndBoxes), 0xC0, 0xD1);
        Add(layouts, TrgCommandLayout.Of(TrgCommandArgumentKind.ValueAndChecksumList), 0xC1, 0xC2);
        Add(layouts, TrgCommandLayout.Of(TrgCommandArgumentKind.HalfwordRuns), 0xC7);
        return layouts;
    }

    private static void Add(Dictionary<int, TrgCommandLayout> layouts, TrgCommandLayout layout, params int[] opcodes)
    {
        foreach (var opcode in opcodes)
        {
            layouts.Add(opcode, layout);
        }
    }
}
