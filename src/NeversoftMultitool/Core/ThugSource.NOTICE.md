# Tony Hawk’s Underground source references

The PRE archive LZSS decoder is a port of Neversoft’s `Core/compress.cpp` and `Sys/File/PRE.cpp`. The PlayStation 2 VRAM allocator reimplements the texture base-address calculations in `LoadTextureGroup` from `Gfx/NGPS/NX/texture.cpp`.

The material and QB readers use flag and token values documented in the engine headers. The skeleton reader uses the layout described by `CSkeletonData::Load` in `Gfx/Skeleton.cpp`.

Project records leave the origin and terms of the reference source copy unspecified.
