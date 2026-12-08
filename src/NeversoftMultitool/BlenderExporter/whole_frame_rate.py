# SPDX-License-Identifier: 0BSD
"""Run the scene at the tick rate of clips the game plays as whole frames."""

import math

import bpy


def whole_frame_rate(manifest):
    """Return the one rate the manifest's whole-frame clips state, or None when no clip states one.

    A whole-frame clip holds frame k for one game tick: its Step keys sit at k / rate seconds. Clips that state
    different rates cannot share one timeline, so they fail the export before anything is saved.
    """
    rates = set()
    for animation in manifest.get("Animations", []):
        rate = animation.get("FramesPerSecond")
        if rate is None:
            continue
        if isinstance(rate, bool) or not isinstance(rate, (int, float)) or not math.isfinite(rate) or rate <= 0:
            raise RuntimeError("A whole-frame clip states a frame rate that is not a positive finite number.")
        rates.add(float(rate))
    if not rates:
        return None
    if len(rates) != 1:
        raise RuntimeError("Whole-frame clips in one export state different frame rates.")
    return rates.pop()


def scene_rate_settings(rate, fps_range, fps_base_range):
    """Return the scene's fps and fps_base whose quotient is the rate, so each stored frame is one scene frame.

    A whole rate is itself over a base of 1. Any other rate, such as 29.97, is the next whole number over a base
    above 1. The ranges are Blender's own limits for the two settings; a rate outside them fails the export.
    """
    fps = max(math.ceil(rate), 1)
    fps_base = fps / rate
    if not fps_range[0] <= fps <= fps_range[1] or not fps_base_range[0] <= fps_base <= fps_base_range[1]:
        raise RuntimeError(f"Whole-frame clips at {rate:g} frames per second are outside Blender's scene rates.")
    return fps, fps_base


def apply_scene_rate(manifest):
    """Set the scene rate before any key, driver or timeline is built from it.

    At Blender's factory 24 fps the keys of a 30 Hz clip fall between scene frames, and playback skips one stored
    frame in five. At the clip's own rate each stored frame is one scene frame: a clip of N frames plays frames
    0 to N - 1, each for one tick, which is the game's clip length of N ticks. Readers of the rate take
    fps / fps_base.
    """
    rate = whole_frame_rate(manifest)
    if rate is None:
        return
    render = bpy.context.scene.render
    properties = render.bl_rna.properties
    fps, fps_base = scene_rate_settings(
        rate,
        (properties["fps"].hard_min, properties["fps"].hard_max),
        (properties["fps_base"].hard_min, properties["fps_base"].hard_max))
    render.fps = fps
    render.fps_base = fps_base
