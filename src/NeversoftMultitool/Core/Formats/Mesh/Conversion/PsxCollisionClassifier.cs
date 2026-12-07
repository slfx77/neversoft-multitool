// SPDX-License-Identifier: 0BSD
namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Which game's reading of a PS1 level face's 16 collision bits applies.</summary>
public enum PsxCollisionDialect
{
    /// <summary>
    ///     Only the bits every PS1-era Neversoft engine tests the same way: the
    ///     no-collision function class, the trigger bit and the camera bit.
    ///     Spider-Man and Apocalypse use this reading; Spider-Man reuses
    ///     0x0004, 0x0080, 0x0100, 0x0400 and 0x0800 for purposes that are not
    ///     established, so the skate meanings must never be applied to it.
    /// </summary>
    Generic,

    /// <summary>
    ///     THPS1 to THPS4 on PS1. Their <c>GetFaceFlags</c> decodes the air
    ///     guide (0x0040), not skateable (0x0100), no wall ride (0x0080) and
    ///     terrain (0x1E00) bits; that decoder exists in no other PS1 game.
    /// </summary>
    Thps
}

/// <summary>The collision class of one PS1 level face, used to colour a collision overlay.</summary>
public enum PsxCollisionClass
{
    /// <summary>Function class one: never tested by any collision query.</summary>
    NoCollide,

    /// <summary>Never blocks; a sweep that crosses it fires the item's TRG command point.</summary>
    Trigger,

    /// <summary>THPS air or vert guide face, normally invisible.</summary>
    AirGuide,

    /// <summary>THPS wall (not skateable) that forbids wall riding.</summary>
    WallNoRide,

    /// <summary>THPS wall (not skateable) that allows wall riding.</summary>
    WallRide,

    /// <summary>THPS skateable face whose jump enters the vert stick-to state.</summary>
    VertLaunch,

    /// <summary>THPS skateable ground.</summary>
    Ground,

    /// <summary>Solid face that camera rays also collide with.</summary>
    SolidCameraBlocking,

    /// <summary>Solid face the camera passes through.</summary>
    Solid
}

/// <summary>
///     Classifies the raw per-face collision word (<c>PsxFace.CollisionFlags</c>)
///     and owns one display colour per class, so the GLB overlay and any later
///     native overlay colour faces identically. The first matching test wins.
/// </summary>
internal static class PsxCollisionClassifier
{
    /// <summary>The colour of ordinary ground and solid faces: the overlay's original green.</summary>
    internal const uint OrdinaryColour = 0x00FF00;

    internal static PsxCollisionClass Classify(ushort flags, PsxCollisionDialect dialect)
    {
        // M3dAsm_LineColijProcessFaces rejects function class one before it
        // reads a vertex, in every PS1-era build.
        if ((flags & 0x0003) == 0x0001)
        {
            return PsxCollisionClass.NoCollide;
        }

        // The same walker records a trigger hit but never makes the face the
        // nearest hit, so it never blocks.
        if ((flags & 0x0002) != 0)
        {
            return PsxCollisionClass.Trigger;
        }

        return dialect == PsxCollisionDialect.Thps ? ClassifyThps(flags) : ClassifyGeneric(flags);
    }

    /// <summary>The class's overlay colour as 0xRRGGBB (sRGB).</summary>
    internal static uint Colour(PsxCollisionClass collisionClass)
    {
        return collisionClass switch
        {
            PsxCollisionClass.NoCollide => 0x808080,
            PsxCollisionClass.Trigger => 0xFF00FF,
            PsxCollisionClass.AirGuide => 0x00FFFF,
            PsxCollisionClass.WallNoRide => 0xFF3333,
            PsxCollisionClass.WallRide => 0xFF9900,
            PsxCollisionClass.VertLaunch => 0xFFFF00,
            PsxCollisionClass.SolidCameraBlocking => 0x00FFAA,
            PsxCollisionClass.Ground or PsxCollisionClass.Solid => OrdinaryColour,
            _ => throw new ArgumentOutOfRangeException(nameof(collisionClass), collisionClass, null)
        };
    }

    /// <summary>The class's overlay colour as a CSS-style <c>#RRGGBB</c> string.</summary>
    internal static string ColourHex(PsxCollisionClass collisionClass)
    {
        return $"#{Colour(collisionClass):X6}";
    }

    /// <summary>The stable camel-case name written to GLB extras and package manifests.</summary>
    internal static string Name(PsxCollisionClass collisionClass)
    {
        return collisionClass switch
        {
            PsxCollisionClass.NoCollide => "noCollide",
            PsxCollisionClass.Trigger => "trigger",
            PsxCollisionClass.AirGuide => "airGuide",
            PsxCollisionClass.WallNoRide => "wallNoRide",
            PsxCollisionClass.WallRide => "wallRide",
            PsxCollisionClass.VertLaunch => "vertLaunch",
            PsxCollisionClass.Ground => "ground",
            PsxCollisionClass.SolidCameraBlocking => "solidCameraBlocking",
            PsxCollisionClass.Solid => "solid",
            _ => throw new ArgumentOutOfRangeException(nameof(collisionClass), collisionClass, null)
        };
    }

    /// <summary>The stable name of a dialect written next to each classified group.</summary>
    internal static string Name(PsxCollisionDialect dialect)
    {
        return dialect switch
        {
            PsxCollisionDialect.Generic => "generic",
            PsxCollisionDialect.Thps => "thps",
            _ => throw new ArgumentOutOfRangeException(nameof(dialect), dialect, null)
        };
    }

    private static PsxCollisionClass ClassifyThps(ushort flags)
    {
        // GetFaceFlags: Face_Air = 0x0040, Face_Skateable = 0x0100 clear,
        // Face_WallRide = 0x0080 clear. An air face hit outside the vert
        // stick-to state is passed through, so it outranks the wall bits.
        if ((flags & 0x0040) != 0)
        {
            return PsxCollisionClass.AirGuide;
        }

        switch (flags & 0x0180)
        {
            case 0x0180:
                return PsxCollisionClass.WallNoRide;
            case 0x0100:
                return PsxCollisionClass.WallRide;
        }

        // A skateable 0x0020 'tagged poly' sets mIsOnTaggedPoly; HandleJump
        // then enters PHYSICS_IN_AIR_STICK_TO, the vert-ramp launch.
        return (flags & 0x0020) != 0 ? PsxCollisionClass.VertLaunch : PsxCollisionClass.Ground;
    }

    private static PsxCollisionClass ClassifyGeneric(ushort flags)
    {
        // M3dZone_LineToItemNotSCached gives camera queries the zero mask
        // 0xFFEFFFFF, so camera rays only hit faces carrying 0x0010.
        return (flags & 0x0010) != 0 ? PsxCollisionClass.SolidCameraBlocking : PsxCollisionClass.Solid;
    }
}
