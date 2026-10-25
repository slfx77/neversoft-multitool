# Source access: Microsoft.Windows.AI.MachineLearning 2.1.74

These directions supplement the unchanged [Microsoft license](license.txt) and
[third-party notices](ThirdPartyNotices.txt) beside this file.

## Identified source and delivered binary

[Microsoft's release mapping](https://learn.microsoft.com/en-us/windows/ai/new-windows-ml/onnx-versions)
identifies Windows ML **2.1.74** with ONNX Runtime **1.24.6**, commit
[`800ac32bc82d562c611d641b1112a8aa9f90c4f9`](https://github.com/microsoft/onnxruntime/tree/800ac32bc82d562c611d641b1112a8aa9f90c4f9).
That commit's [dependency manifest](https://raw.githubusercontent.com/microsoft/onnxruntime/800ac32bc82d562c611d641b1112a8aa9f90c4f9/cmake/deps.txt)
pins Eigen commit **1d8b82b0740839c0de7f1242a3585e3390ff5f33**.

The delivered Windows x64 `onnxruntime.dll` matches the unmodified package file:
21,659,280 bytes; SHA-256
`3cffeff2d7c25b247a814212baab70eb1f37d727335d4c813ed73785df80a794`.
Its file/product version is `1.24.20260504.1.7444c45`. The mapping above is
supplier-declared; exact binary reproduction and an independent source-to-object
history are not established. No omitted source modification has been observed.

## Obtain and modify the covered Eigen source

Download the [pinned Eigen source ZIP](https://github.com/eigen-mirror/eigen/archive/1d8b82b0740839c0de7f1242a3585e3390ff5f33/eigen-1d8b82b0740839c0de7f1242a3585e3390ff5f33.zip)
and verify it before extraction:

- Size: **4,075,744 bytes**.
- SHA-1 (the ONNX Runtime manifest's check): `05b19b49e6fbb91246be711d801160528c135e34`.
- SHA-256 (independently checked archive): `6a60d76351f97132669daeeb721d6bf14b008101883ad2d687a3201c5c461eb0`.

Retain the extracted `Eigen/` sources and `COPYING.MPL2`. The package notices
identify Eigen under the Mozilla Public License 2.0; its source and modifications
remain subject to that license. It grants rights to use, modify and distribute
the covered source subject to its terms. These application directions do not
restrict those rights. The complete license is in the archive and is also
included in the accompanying `ThirdPartyNotices.txt`.

The pinned [Eigen build recipe](https://raw.githubusercontent.com/microsoft/onnxruntime/800ac32bc82d562c611d641b1112a8aa9f90c4f9/cmake/external/eigen.cmake)
applies both of these publicly available source patches, in this order:

1. [s390x-build.patch](https://raw.githubusercontent.com/microsoft/onnxruntime/800ac32bc82d562c611d641b1112a8aa9f90c4f9/cmake/patches/eigen/s390x-build.patch)
2. [s390x-build-werror.patch](https://raw.githubusercontent.com/microsoft/onnxruntime/800ac32bc82d562c611d641b1112a8aa9f90c4f9/cmake/patches/eigen/s390x-build-werror.patch)

Save those exact patch files outside the extracted source directory. With a
`patch` utility, run from the extracted Eigen root, substituting their actual
paths:

```sh
patch --binary --ignore-whitespace -p1 < /path/to/s390x-build.patch
patch --binary --ignore-whitespace -p1 < /path/to/s390x-build-werror.patch
```

Keep both patches even for an x64 source set: the declared recipe applies both,
and the first also changes `Eigen/src/Core/RandomImpl.h`. Use the pinned ONNX
Runtime tree above for its build configuration and dependency instructions.
This source-access note does not claim that a replacement DLL has been built
or that arbitrary modified binaries are compatible with the application.

## Original Microsoft source-request fallback

The accompanying Microsoft notice also offers source through
<http://3rdpartysource.microsoft.com>. Alternatively, its original instructions
allow a check or money order for **US $5.00**, including the product name,
open-source component name and version number, addressed to:

```text
Source Code Compliance Team
Microsoft Corporation
One Microsoft Way
Redmond, WA 98052
USA
```

Identify the product as `Microsoft.Windows.AI.MachineLearning 2.1.74` and the
component as Eigen at the commit above. This preserves Microsoft's original
fallback; the pinned download and patches are the direct source-access route.
