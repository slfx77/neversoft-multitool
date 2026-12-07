using NeversoftMultitool.Core.BinaryIO;
using static NeversoftMultitool.Core.Formats.Trg.TrgCommandArguments;
using static NeversoftMultitool.Core.Formats.Trg.TrgCommandMetadata;

namespace NeversoftMultitool.Core.Formats.Trg;

/// <summary>
///     Disassembles TRG command lists (AUTOEXEC, COMMANDPOINT, RESTART nodes)
///     and bytecode scripts (BADDY, SCRIPTPOINT nodes).
/// </summary>
public static class TrgCommandList
{
    /// <summary>
    ///     Parses a command list (used by AUTOEXEC, COMMANDPOINT, RESTART nodes):
    ///     uint16 opcodes, each followed by its arguments, ended by 0xFFFF.
    ///     <paramref name="isSpiderMan" /> (TRG v2.1) selects the argument sizes of
    ///     the executable family that reads the file, because a few opcodes take
    ///     different arguments in Spider-Man and in THPS.
    /// </summary>
    internal static List<TrgCommand> ParseCommandList(EndianBinaryReader reader, int maxBytes, bool isSpiderMan)
    {
        return Decode(reader, maxBytes, isSpiderMan ? SpiderManCommandLayouts : ThpsCommandLayouts);
    }

    /// <summary>
    ///     Parses a command list for a caller that does not say which executable
    ///     family reads it. The opcodes whose sizes differ between Spider-Man and
    ///     THPS keep the sizes this decoder used before the families were told
    ///     apart (<see cref="TrgCommandMetadata.UndialectedCommandLayouts" />);
    ///     every other opcode is read exactly as the family-aware overload reads it.
    /// </summary>
    internal static List<TrgCommand> ParseCommandList(EndianBinaryReader reader, int maxBytes)
    {
        return Decode(reader, maxBytes, UndialectedCommandLayouts);
    }

    private static List<TrgCommand> Decode(
        EndianBinaryReader reader,
        int maxBytes,
        IReadOnlyDictionary<int, TrgCommandLayout> familyLayouts)
    {
        var commands = new List<TrgCommand>();
        var endPos = reader.BaseStream.Position + maxBytes;

        while (reader.BaseStream.Position + 2 <= endPos)
        {
            var opcode = reader.ReadUInt16();
            if (opcode == 0xFFFF)
            {
                break;
            }

            // An opcode no executable sizes is read without arguments. If it does
            // take some, the opcodes after it are read out of step.
            var args = new List<object>();
            if (TryGetLayout(opcode, familyLayouts, out var layout))
            {
                TrgCommandArguments.Read(reader, endPos, layout, args);
            }

            commands.Add(new TrgCommand
            {
                Opcode = opcode,
                Name = CommandNames.GetValueOrDefault(opcode, $"Unknown_0x{opcode:X4}"),
                Args = args.Count > 0 ? args : null
            });
        }

        return commands;
    }

    /// <summary>
    ///     Parses a bytecode script (used by BADDY and SCRIPTPOINT nodes).
    ///     Stack-based: 0x21xx = value ops, 0x42xx = command ops, values below 0x2000 are literals.
    /// </summary>
    internal static List<TrgScriptOp> ParseScript(EndianBinaryReader reader, int maxBytes)
    {
        var ops = new List<TrgScriptOp>();
        var endPos = reader.BaseStream.Position + maxBytes;

        while (reader.BaseStream.Position + 2 <= endPos)
        {
            var opcode = reader.ReadUInt16();

            // C_DONE terminates the script
            if (opcode == 0x4100)
            {
                ops.Add(new TrgScriptOp
                {
                    Opcode = $"0x{opcode:X4}",
                    Name = "C_DONE"
                });
                break;
            }

            if (opcode < 0x2000)
            {
                // Literal value — push as integer
                ops.Add(new TrgScriptOp
                {
                    Opcode = $"0x{opcode:X4}",
                    Name = "LITERAL",
                    Value = opcode
                });
                continue;
            }

            var name = ScriptOpNames.GetValueOrDefault(opcode, $"Unknown_0x{opcode:X4}");
            var op = new TrgScriptOp
            {
                Opcode = $"0x{opcode:X4}",
                Name = name
            };

            // Parse arguments based on opcode
            switch (opcode)
            {
                case 0x212F: // V_MODEL_CHECKSUM — align4, uint32 hash
                case 0x4293: // C_SET_FMV_CHECKSUM — align4, uint32
                case 0x2135: // V_CHECKSUM_2 — align4 + uint32
                    Align4(reader);
                    if (reader.BaseStream.Position + 4 <= endPos)
                    {
                        op.Value = $"0x{reader.ReadUInt32():X8}";
                    }

                    break;

                case 0x2100: // V_HEALTH
                case 0x2101: // V_DAMAGE
                case 0x2114: // V_VARIABLE_0
                case 0x2115: // V_VARIABLE_1
                case 0x2120: // V_REGISTER — uint16 index
                case 0x2121: // V_HEIGHT
                case 0x2122: // V_TIMER
                case 0x2123: // V_APPLY_GRAVITY
                case 0x2124: // V_MODEL_INDEX
                case 0x2129: // V_RANDOM
                case 0x212D: // V_FACING
                case 0x212E: // V_COUNTER
                case 0x2131: // V_GRAVITY_FLAG
                case 0x4101: // C_GOTO — label index
                case 0x4102: // C_GOTO_BREAK — label index
                case 0x4104: // C_LABEL
                case 0x4115: // C_IF_FLAG_SET
                case 0x4116: // C_IF_FLAG_CLEAR
                case 0x4202: // C_RUN_ANIM
                case 0x4227: // C_SET_BOUNCE_ANIM
                case 0x4292: // C_SPARK
                case 0x4296: // C_MIDI_FADE_IN
                case 0x4297: // C_MIDI_FADE_OUT
                case 0x4298: // C_SHAKE_CAMERA
                case 0x4299: // C_SET_FMV_TRACK
                case 0x42A2: // C_SET_WATER_DAMAGE
                case 0x42C0: // C_GOALCOUNTER
                case 0x4303: // C_SET_MOVE_SPEED
                case 0x4305: // C_SET_SOLID
                case 0x4309: // C_IS_BOUNCY
                case 0x4503: // C_MAKE_RAIN
                    if (reader.BaseStream.Position + 2 <= endPos)
                    {
                        op.Value = reader.ReadUInt16();
                    }

                    break;

                case 0x4290: // C_PLAY_SFX — int16
                case 0x4291: // C_PLAY_POSITIONAL_SFX
                case 0x4507: // C_PLAY_LOOPING_SFX
                    if (reader.BaseStream.Position + 2 <= endPos)
                    {
                        op.Value = reader.ReadInt16();
                    }

                    break;

                case 0x4508: // C_PLAY_LOOPING_POSITIONAL_SFX — int16, uint16
                    if (reader.BaseStream.Position + 4 <= endPos)
                    {
                        var sfx = reader.ReadInt16();
                        var param = reader.ReadUInt16();
                        op.Value = new object[] { sfx, param };
                    }

                    break;

                case 0x2125: // V_ATTRIBUTE — uint16, uint16
                    if (reader.BaseStream.Position + 4 <= endPos)
                    {
                        op.Value = new object[] { reader.ReadUInt16(), reader.ReadUInt16() };
                    }

                    break;

                case 0x2127: // V_ANGULAR_VELOCITY — 3x int16
                case 0x2128: // V_ANGULAR_ACCELERATION
                case 0x2134: // V_VELOCITY
                case 0x2137: // V_ANGLES
                    if (reader.BaseStream.Position + 6 <= endPos)
                    {
                        op.Value = new object[] { reader.ReadInt16(), reader.ReadInt16(), reader.ReadInt16() };
                    }

                    break;

                case 0x429B: // C_SMOKEJET_ON — 6 uint16
                    if (reader.BaseStream.Position + 12 <= endPos)
                    {
                        var vals = new object[6];
                        for (var i = 0; i < 6; i++)
                        {
                            vals[i] = reader.ReadUInt16();
                        }

                        op.Value = vals;
                    }

                    break;

                case 0x429C: // C_FLASH_SCREEN — 5 uint16 (r,g,b,duration,sort)
                    if (reader.BaseStream.Position + 10 <= endPos)
                    {
                        var vals = new object[5];
                        for (var i = 0; i < 5; i++)
                        {
                            vals[i] = reader.ReadUInt16();
                        }

                        op.Value = vals;
                    }

                    break;

                case 0x4306: // C_SCALE_X — int16 percent, uint16 frames
                case 0x4307: // C_SCALE_Y
                case 0x4308: // C_SCALE_Z
                    if (reader.BaseStream.Position + 4 <= endPos)
                    {
                        op.Value = new object[] { reader.ReadInt16(), reader.ReadUInt16() };
                    }

                    break;

                case 0x42B0: // C_TEXT_MESSAGE — null-terminated string, align 2
                    op.Value = ReadString(reader, endPos);
                    break;

                case 0x4201: // C_CYCLE_ANIM — anim, speed
                case 0x4304: // C_SCALE_ALL — percent, frames
                    if (reader.BaseStream.Position + 4 <= endPos)
                    {
                        op.Value = new object[] { reader.ReadUInt16(), reader.ReadUInt16() };
                    }

                    break;

                case 0x4302: // C_SET_ROTATION — 3x int16 (XYZ angular speed)
                    if (reader.BaseStream.Position + 6 <= endPos)
                    {
                        op.Value = new object[] { reader.ReadInt16(), reader.ReadInt16(), reader.ReadInt16() };
                    }

                    break;

                case 0x4220: // C_MOVE_TO_ABSOLUTE — align4 + 3x int32
                case 0x4222: // C_MOVE_RELATIVE — align4 + 3x int32
                    Align4(reader);
                    if (reader.BaseStream.Position + 12 <= endPos)
                    {
                        op.Value = new object[]
                        {
                            reader.ReadInt32() / 4096.0,
                            reader.ReadInt32() / 4096.0,
                            reader.ReadInt32() / 4096.0
                        };
                    }

                    break;

                case 0x4200: // C_LOAD_MODEL — null-terminated string
                    op.Value = ReadString(reader, endPos);
                    break;

                // No-arg script opcodes
                case 0x212A: // V_MY_NODE
                case 0x212C: // V_INPUT_SIGNAL
                case 0x2132: // V_BRUCE_XZ_DIST
                case 0x2133: // V_LINE_OF_SIGHT
                case 0x2136: // V_FMV_FRAME
                case 0x2140: // V_POS_X
                case 0x2141: // V_POS_Y
                case 0x2142: // V_POS_Z
                case 0x2150: // V_PLAYER_X
                case 0x2151: // V_PLAYER_Y
                case 0x2152: // V_PLAYER_Z
                case 0x2200: // V_COLLISION_COUNT
                case 0x4105: // C_READ_LABELS
                case 0x4107: // C_STOP
                case 0x4117: // C_IF_WHAT_IF
                case 0x4119: // C_IF_INVULNERABLE
                case 0x4120: // C_ENDIF
                case 0x4203: // C_DISPLAY_ON
                case 0x4204: // C_DISPLAY_OFF
                case 0x4205: // C_DIE_QUIETLY
                case 0x4226: // C_ZERO_VELOCITY
                case 0x4240: // C_RESET_INPUT
                case 0x4281: // C_WAIT_FOR_SIGNAL
                case 0x4294: // C_START_FMV
                case 0x4295: // C_NOP
                case 0x429D: // C_NOP_FR
                case 0x429E: // C_SET_WATER_LEVEL
                case 0x429F: // C_SMOKEJET_OFF
                case 0x42A6: // C_MOVE_TO_SELF
                case 0x4300: // C_WAIT_FOR_COLLISION
                case 0x4301: // C_SHATTER
                case 0x4509: // C_STOP_LOOPING_SFX
                    break;

                case 0x4118: // C_IF_SPATIAL — two int16 operands
                    if (reader.BaseStream.Position + 4 <= endPos)
                    {
                        op.Value = new object[] { reader.ReadInt16(), reader.ReadInt16() };
                    }

                    break;

                // Opcodes that take a script value (recursive-ish in the reference impl)
                // For now, treat as consuming one uint16
                case 0x4110: // C_ADD
                case 0x4112: // C_IF_GT
                case 0x4113: // C_IF_LT
                case 0x4114: // C_IF_EQ
                case 0x4221: // C_MOVE_TO_NODE
                case 0x4280: // C_WAIT
                case 0x212B: // V_LINKED_NODE
                case 0x42B1: // C_SEND_PULSE_TO_LINKS
                case 0x42B3: // C_SEND_SIGNAL_TO_NODE
                case 0x42B4: // C_SEND_PULSE_TO_NODE
                    if (reader.BaseStream.Position + 2 <= endPos)
                    {
                        op.Value = reader.ReadUInt16();
                    }

                    break;
            }

            ops.Add(op);
        }

        return ops;
    }
}
