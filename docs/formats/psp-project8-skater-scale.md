# Project 8 PSP stock skater scale

The retail frontend calls `load_pro_skater` from the skater menu in
`scripts/game/menu/skateshop.qb.psp`. In `scripts/skater_helpers.qb.psp`,
`refresh_skater_model` calls `RefreshSkaterModel`, `RefreshSkaterScale`, and
`RefreshSkaterVisibility` for the same skater and selected profile. The
debug model menu uses its own appearance, which can omit the gameplay scale.

In the US Final `BOOT.BIN`, the `RefreshSkaterScale` registration points to
`0x1CB20C`. It passes the selected profile to the model component with script
key `AEE1AF7D`. In `scripts/game/casutils.qb.psp`, that key identifies
`scale_model_from_appearance`, which calls `model_apply_scale`. The script
resets scale, applies body shape, invokes `ModelApplyObjectScale`, and then
processes editable joint scales.

The model builder dispatches the `ModelApplyObjectScale` key `50F1285B`
at `0x5BE3C`. With no command-level `body_shape` override, it calls the
method at `0x5B284`, which reads the appearance's top-level `scale` key
`13B9DA7B`. The reader at `0x501D0` accepts either a scalar or a vector.
The call at `0x5B308` writes the result to the model-wide scale setter at
`0x6AC94`. In Rev1 the corresponding refresh, dispatch, and setter addresses
are `0x1CAE78`, `0x5BAFC`, and `0x6A954`.

Both retail revisions declare the same uniform scales for Lyn-z Adams
Hawkins (0.90), Nyjah Huston (0.77), Rodney Mullen (0.97), Paul Rodriguez
(0.93), Ryan Sheckler (0.90), Daewon Song (0.95), and Stevie Williams
(0.97). Their stock body and model-viewer body paths agree. NMT stores the
scale above the rig in its model document so the authored bone channels
and inverse binds keep their original values.

The retail selector runs `SkateshopBehavior1`. Both branches start
`Pro_Idle04a` and one later plays `Pro_Idle04b`. The main menu starts
`animload_THPS7_FrontEnd` from `scripts/allanims.qb.psp`, which registers both
clips for the THPS7 human rig. The clips are in `z_mainmenu.pak.psp` at keys
`2952F64A` and `B049A6A4`. The model document carries both actions on the
original 52-joint rig. Model inspection and posed portraits start with
`Pro_Idle04a`. This also covers the gameplay outfits of Mike Vallely
(0.98), Christian Hosoi, Kevin Staab, and Zombie.

In Models, choose the skater and open Animations to select or export a
selector action. The CLI uses `mesh skater "<installation or datap.wad>"
hawk --list-shop-animations` to list the two actions. Use
`--shop-animation Pro_Idle04b` to export the alternate action on Tony's
original outfit.

## Menu animation library

`ska "<path to datap.wad or z_mainmenu.pak.psp>" -o "<directory>"` uses the
installation's original key tables and 52-joint `THPS7_human` rig. The
export contains 44 named actions registered by `z_mainmenu_startup` through
`animload_THPS7_FrontEnd` and `animload_THPS7_SuperModels`. Use `--verbose`
to list the action names. GLB and direct Blender export preserve the
declared clip duration when the last pose is held. A loose menu PAK needs
its original sibling resources in the extracted `datap` tree.

`Ped_F_Idle_01` belongs to the SuperModels registry. The one-track
platform animation at key `0A7BDBEF` has a separate role in the same PAK.
