// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Townspeople;
using NeversoftMultitool.Core.Formats.Qb;
using NeversoftMultitool.Tests.Core.Formats.Qb;
using static NeversoftMultitool.Core.QbKey.QbKey;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Ps2Scene.Townspeople;

/// <summary>What people and animals do at the start, on short scripts in the games' own language.</summary>
public sealed class ActorScriptTests
{
    [Fact]
    public void OneAnimationWithoutAnEndIsTheirWholeOpening()
    {
        var opening = Follow("""
            script main
            Obj_PlayAnim Anim = GetUp
            Obj_WaitAnimFinished
            Obj_PlayAnim Anim = Sit Cycle
            Obj_PlayAnim Anim = Never
            endscript
            """);

        Assert.Equal(["Sit"], Clips(opening, "GetUp", "Sit", "Never"));
        Assert.True(opening.IsThere);
        Assert.Null(opening.Problem);
    }

    [Fact]
    public void AnEndlessRoundIsFollowedForAWhile()
    {
        var opening = Follow("""
            script main
            begin
            Obj_PlayAnim Anim = Look
            Obj_WaitAnimFinished
            Obj_PlayAnim Anim = Scratch
            Obj_WaitAnimFinished
            repeat
            endscript
            """);

        var clips = Clips(opening, "Look", "Scratch");
        Assert.Equal(["Look", "Scratch", "Look", "Scratch"], clips.Take(4));
        Assert.Equal(6, clips.Count(static clip => clip == "Look"));
        Assert.Null(opening.Problem);
    }

    /// <summary>Underground 2 keeps the script of every state in a table.</summary>
    [Fact]
    public void AStateAndAJumpLeadToOtherScripts() => Assert.Equal(["Wave"], Clips(Follow("""
        Ped_StateLogic_Table = { STATE_idle = { script_ped_state = idle } }
        script main
        Ped_SetLogicState STATE_idle
        Obj_PlayAnim Anim = Never
        endscript
        script idle
        goto wave_on params = { }
        endscript
        script wave_on
        Obj_PlayAnim Anim = Wave Cycle
        endscript
        """), "Wave", "Never"));

    [Fact]
    public void AnotherScriptBesideTheFirstTakesItsParameters() => Assert.Equal(["Dance"], Clips(Follow("""
        script main
        Obj_SpawnScript move Params = { clip = Dance }
        Obj_PlayAnim Anim = Never
        endscript
        script move clip = Stand
        Obj_PlayAnim Anim = <clip Cycle
        endscript
        """), "Dance", "Stand", "Never"));

    [Theory]
    [InlineData("Die", false)]
    [InlineData("Obj_Invisible", false)]
    [InlineData("Obj_Visible", true)]
    public void SomeLeaveTheLevelAtOnce(string command, bool isThere) =>
        Assert.Equal(isThere, Follow($"script main\n{command}\nendscript").IsThere);

    [Fact]
    public void APartCanBeSwitchedOffAndOn()
    {
        var opening = Follow("""
            script main
            SwitchOffAtomic board
            SwitchOffAtomic hat
            SwitchOnAtomic hat
            Obj_PlayAnim Anim = Sit Cycle
            endscript
            """);

        Assert.Equal([HashLower("board")], Assert.Single(opening.Moments).Hidden);
    }

    /// <summary>One goal's people ask whether another one is there. What only a running game knows gets a no.</summary>
    [Fact]
    public void QuestionsAboutOthersAreAnsweredFromTheLevel() => Assert.Equal(["Here", "Quiet"], Clips(Follow("""
        script main
        if IsAlive name = friend
        Obj_PlayAnim Anim = Here
        endif
        if ObjectExists id = stranger
        Obj_PlayAnim Anim = Never
        endif
        if IsRaining
        Obj_PlayAnim Anim = Never
        else
        Obj_PlayAnim Anim = Quiet
        endif
        endscript
        """), "Here", "Quiet", "Never"));

    [Fact]
    public void TheScriptCanGiveASize()
    {
        var size = Follow("script main\nObj_ApplyScaling x = 0.5 y = 2\nendscript").Size;

        Assert.Equal((0.5f, 2), (size?.Value("x"), size?.Value("y")));
    }

    [Fact]
    public void WhatTheyDidBeforeAScriptWentWrongCounts()
    {
        var opening = Follow("""
            script main
            Obj_PlayAnim Anim = Sit
            if ( 1 + )
            endif
            endscript
            """);

        Assert.Equal(["Sit"], Clips(opening, "Sit"));
        Assert.NotNull(opening.Problem);
    }

    private static ActorScript.Opening Follow(string text) => ActorScript.Follow(
        new QbScriptSet([QbSource.Read(text)]), HashLower("main"), isFemale: false, new TownLots(1), static name => name == HashLower("friend"));

    private static string[] Clips(ActorScript.Opening opening, params string[] names) =>
        [.. opening.Moments.Select(moment => names.Single(name => HashLower(name) == moment.Clip))];
}
