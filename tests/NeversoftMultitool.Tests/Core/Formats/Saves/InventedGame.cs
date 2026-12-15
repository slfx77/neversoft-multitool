// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Formats.Qb;
using NeversoftMultitool.Tests.Core.Formats.Qb;

namespace NeversoftMultitool.Tests.Core.Formats.Saves;

/// <summary>A game folder with a few scripts of its own, so the tests of saves need neither a disc nor anybody's save.</summary>
internal sealed class InventedGame : IDisposable
{
    private const string Build = "GAME";

    internal InventedGame()
    {
        Root = Directory.CreateTempSubdirectory("nmt-save-").FullName;
        Add("scripts/game/misc/compress.qb", "WriteToBuffer_CompressionLookupTable_8 = [ alpha beta ]");
        Add("scripts/game/levels.qb", "Level_AA = { structure_name = Level_AA name = \"Test Town\" level = \"AA\" }");
        Add("scripts/game/goals/goal_utilities.qb",
            """
            Goal_Gaps_GenericParams = { goal_text = "shared" record_type = score }
            Goal_Race_GenericParams = { competition record_type = score }
            script AddGoal_Gaps
            if GotParam version
            FormatText TextName = goal_type "Gaps%v" v = <version
            else
            <goal_type = "Gaps"
            endif
            GoalManager_AddGoal name = <goal_id { params = { Goal_Gaps_GenericParams } }
            endscript
            script AddGoal_Race
            GoalManager_CreateGoalName goal_type = "Race"
            GoalManager_AddGoal name = <goal_id { params = { Goal_Race_GenericParams } }
            endscript
            script AddGoal_Combo
            <goal_type = "Combo"
            GoalManager_AddGoal name = <goal_id { params = { record_type = score time = 120 <...> } }
            endscript
            """);
        Add("levels/AA/AA_scripts.qb",
            """
            aa_fountain = "Jump the fountain"
            script AA_Goals
            AddGoal_Gaps {
            version = 2
            gaps = [ { score = 1 text = "inner" } ]
            view_goals_text = aa_fountain
            record_type = time
            }
            AddGoal_Gaps { classic_mode_goal goal_text = "Find it" }
            AddGoal_Race { view_goals_text = "One" }
            AddGoal_Race { view_goals_text = "Another" }
            AddGoal_Combo { goal_text = "Keep going" }
            endscript
            """);
        Add("scripts/game/cas_parts.qb",
            """
            master_editable_list = [ { part = torso } { part = head } ]
            master_uv_list = [ { part = logo material = cloth pass = 1 } ]
            master_scaling_list = [ { part = head_bone_group } { part = torso_bone_group } ]
            torso = [
            { desc_id = shirt frontend_desc = "Plain shirt" mesh = "models/shirt.skin" default_h = 10 default_s = 20 default_v = 30 }
            ]
            head = [
            { desc_id = face frontend_desc = "Face" mesh = "models/face.skin" replace = "old.png" with = "new" replace1 = "a" with1 = "b" in1 = torso }
            ]
            """);
        // Only looked for, to tell the folder of the skater editor.
        Write("models/skater_male/skater_male.skin.ps2", []);
    }

    /// <summary>The game's folder.</summary>
    internal string Root { get; }

    /// <summary>The folder in it that holds the scripts.</summary>
    internal string BuildFolder => Path.Combine(Root, Build);

    /// <summary>Puts a save beside the game.</summary>
    /// <param name="name">The file's name.</param>
    /// <param name="summary">The summary's fields, as a script would write them.</param>
    /// <param name="data">The data's fields.</param>
    /// <returns>The save's path.</returns>
    internal string Save(string name, string summary, string data)
    {
        var path = Path.Combine(Root, name);
        File.WriteAllBytes(path, SaveBuilder.Save(31, SaveBuilder.Struct(Fields(summary)), SaveBuilder.Struct(Fields(data))));
        return path;
    }

    /// <summary>The fields of a struct written as a script would write them.</summary>
    internal static IReadOnlyList<QbStructBuffer.Component> Fields(string text) =>
        QbScriptStruct.Read(QbSource.Read($"fields = {{ {text} }}").RequireGlobal("fields"));

    public void Dispose() => Directory.Delete(Root, recursive: true);

    private void Add(string place, string script) => Write(place, QbSource.Bytes(script));

    private void Write(string place, byte[] bytes)
    {
        var path = Path.Combine(BuildFolder, place);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, bytes);
    }
}
