# SPDX-License-Identifier: 0BSD
"""Pack a PNG whose channels represent original asset values."""

import os
import tempfile

import bpy


def pack(data, name, colorspace="Non-Color"):
    # Pack the source PNG directly to avoid display transforms, re-encoding and alpha synthesis.
    fd, path = tempfile.mkstemp(prefix="nmt-source-image-", suffix=".png")
    try:
        with os.fdopen(fd, "wb") as stream:
            stream.write(data)
        image = bpy.data.images.load(path, check_existing=False)
        image.name = name
        image.colorspace_settings.name = colorspace
        image.alpha_mode = "CHANNEL_PACKED"
        try:
            image.pack(data=data, data_len=len(data))
        except (TypeError, AttributeError):
            image.pack()
        if image.packed_file is None:
            raise RuntimeError(f"Could not retain the source PNG for {name}")
        image.filepath = "//" + name + ".png"
        return image
    finally:
        os.remove(path)
