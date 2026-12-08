namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

public enum ModelVisibilityGroupSource
{
    TriggerRange,
    AlternateGeometry,

    /// <summary>
    ///     Content gated on a game-state conditional inside a TRG entity script
    ///     (e.g. Spider-Man's C_IF_WHAT_IF easter-egg spawns).
    /// </summary>
    TriggerCondition,

    /// <summary>
    ///     A fully loader-invisible mesh rendered as the engine's forced-blend
    ///     apparition at its TRG entity placement (l1a2's Watcher head).
    /// </summary>
    HiddenApparition,

    /// <summary>
    ///     One model of a file a main-menu table shows one model at a time
    ///     (Spider-Man PS1 icons.psx through shell.bin's menu records).
    /// </summary>
    MenuModelChoice,

    /// <summary>
    ///     A part the game hides with its per-part mask, which the game's code
    ///     sets and the model file does not store (Spider-Man PS1 figures).
    /// </summary>
    EnginePartMask,

    /// <summary>
    ///     The objects a level's companion file places on top of the main
    ///     geometry, shown or hidden together as one layer.
    /// </summary>
    CompanionLayer
}
