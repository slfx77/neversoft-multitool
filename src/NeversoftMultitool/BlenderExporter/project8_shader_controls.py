# SPDX-License-Identifier: 0BSD
"""Scene controls for supplied Project 8 PS3 shader inputs."""

import bpy


def bind_scene_value(socket, property_name, default, description):
    scene = bpy.context.scene
    if property_name not in scene:
        scene[property_name] = default
        scene.id_properties_ui(property_name).update(description=description)
    driver = socket.driver_add("default_value").driver
    driver.type = "AVERAGE"
    variable = driver.variables.new()
    variable.name = "source_value"
    variable.type = "SINGLE_PROP"
    variable.targets[0].id_type = "SCENE"
    variable.targets[0].id = scene
    variable.targets[0].data_path = f'["{property_name}"]'


def bind_shader_time(socket):
    bind_scene_value(socket, "Project 8 Shader Time", 0.0,
                     "Supplied Project 8 PS3 shader time. The original game clock scale is unverified.")
