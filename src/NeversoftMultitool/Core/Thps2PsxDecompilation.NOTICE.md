# Tony Hawk’s Pro Skater 2 PlayStation prototype

The PlayStation animation decompressor is a mechanical port of `DecompressStream` in the matching prototype decompilation’s `DECOMP.cpp`. The power-up placement resolver copies the pickup type and model lookup table from the matched `CPowerUp::CPowerUp` constructor. It uses the same table for Tony Hawk’s Pro Skater and Tony Hawk’s Pro Skater 2.

Other PlayStation readers cite the decompilation for specific behaviors, including `Trick_Skip` for animation record widths and `Pal_LoadPalette` for palette transparency.
