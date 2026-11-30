# Nintendo 64 Sound Tools 3.14 effect playback

The effect timeline resolver copies the 128 signed 16-bit values of the equal-power gain table from Sound Tools 3.14’s `n_env.c`. The playback resolver reproduces the initial-note pitch calculation associated with `__MusIntRemapPtrBank` and the polynomial, precision and rounding used by `__MusIntPowerOf2`.

The timeline resolver identifies the reference kit and source files. Project records leave the origin and terms of that copy unspecified.
