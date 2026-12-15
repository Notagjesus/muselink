r"""Janus Blender test render.

Created by Ivan Shaw with Daedalus (Muse), a team effort, 2026-12-14.

Run headless from PowerShell, adjusting the Blender path if needed:
  & "C:\Program Files\Blender Foundation\Blender 5.1\blender.exe" `
      --background --factory-startup --python-exit-code 1 `
      --python .\blender_test_render.py -- --output .\janus-doorway.png

The script builds a simple two-pillared doorway (Janus), lights it,
frames it with a camera, and renders one PNG. No add-ons required.
"""

import argparse
import math
import os
import sys

import bpy


def parse_args():
    argv = sys.argv[sys.argv.index("--") + 1:] if "--" in sys.argv else []
    parser = argparse.ArgumentParser()
    parser.add_argument("--output", default="janus-doorway.png")
    parser.add_argument("--width", type=int, default=1280)
    parser.add_argument("--height", type=int, default=720)
    return parser.parse_args(argv)


def clear_scene():
    bpy.ops.object.select_all(action="SELECT")
    bpy.ops.object.delete(use_global=False)
    for collection in (bpy.data.meshes, bpy.data.cameras, bpy.data.lights):
        for item in list(collection):
            if item.users == 0:
                collection.remove(item)


def material(name, color, metallic=0.0, roughness=0.45, emission=None, strength=0.0):
    mat = bpy.data.materials.new(name=name)
    mat.use_nodes = True
    bsdf = mat.node_tree.nodes["Principled BSDF"]
    bsdf.inputs["Base Color"].default_value = (*color, 1.0)
    bsdf.inputs["Metallic"].default_value = metallic
    bsdf.inputs["Roughness"].default_value = roughness
    if emission is not None:
        # Blender 4.x/5.x Principled BSDF emission inputs.
        if "Emission Color" in bsdf.inputs:
            bsdf.inputs["Emission Color"].default_value = (*emission, 1.0)
        elif "Emission" in bsdf.inputs:
            bsdf.inputs["Emission"].default_value = (*emission, 1.0)
        if "Emission Strength" in bsdf.inputs:
            bsdf.inputs["Emission Strength"].default_value = strength
    return mat


def add_box(name, location, scale, mat):
    bpy.ops.mesh.primitive_cube_add(location=location)
    obj = bpy.context.object
    obj.name = name
    obj.dimensions = scale
    bpy.ops.object.transform_apply(location=False, rotation=False, scale=True)
    if mat:
        obj.data.materials.append(mat)
    return obj


def look_at(obj, target):
    direction = [target[i] - obj.location[i] for i in range(3)]
    obj.rotation_euler = (
        math.atan2(math.hypot(direction[0], direction[1]), direction[2]) - math.pi / 2
        if False else 0.0,
        0.0,
        math.atan2(direction[1], direction[0]) - math.pi / 2,
    )
    # Use Blender's track-to math via direction vector for reliability.
    from mathutils import Vector

    obj.rotation_euler = Vector(direction).to_track_quat("-Z", "Y").to_euler()


def main():
    args = parse_args()
    clear_scene()

    stone = material("Janus Stone", (0.16, 0.18, 0.22), metallic=0.15, roughness=0.38)
    gold = material("Janus Gold", (0.85, 0.55, 0.15), metallic=0.9, roughness=0.25)
    glow = material(
        "Doorway Glow",
        (0.05, 0.35, 0.65),
        roughness=0.2,
        emission=(0.1, 0.55, 1.0),
        strength=2.5,
    )
    floor_mat = material("Floor", (0.05, 0.055, 0.07), roughness=0.7)

    # Floor and the two faces/pillars of Janus.
    add_box("Floor", (0, 0, -0.08), (14, 10, 0.16), floor_mat)
    add_box("Left Pillar", (-1.55, 0, 2.0), (0.85, 0.85, 4.0), stone)
    add_box("Right Pillar", (1.55, 0, 2.0), (0.85, 0.85, 4.0), stone)
    add_box("Lintel", (0, 0, 4.25), (4.15, 0.95, 0.7), stone)
    add_box("Threshold", (0, 0, 0.12), (4.15, 1.25, 0.24), gold)

    # Glowing doorway plane between the pillars.
    bpy.ops.mesh.primitive_plane_add(location=(0, 0.18, 2.0))
    door = bpy.context.object
    door.name = "Doorway"
    door.dimensions = (2.25, 3.75, 0)
    door.rotation_euler = (math.radians(90), 0, 0)
    bpy.ops.object.transform_apply(location=False, rotation=False, scale=True)
    door.data.materials.append(glow)

    # Gold keystone.
    add_box("Keystone", (0, -0.52, 4.25), (0.65, 0.12, 0.55), gold)

    # Lights.
    bpy.ops.object.light_add(type="AREA", location=(-4.5, -5.5, 6.5))
    key = bpy.context.object
    key.name = "Key Light"
    key.data.energy = 900
    key.data.shape = "RECTANGLE"
    key.data.size = 5
    key.data.size_y = 3
    look_at(key, (0, 0, 2))

    bpy.ops.object.light_add(type="POINT", location=(0, -1.2, 2.2))
    fill = bpy.context.object
    fill.name = "Doorway Fill"
    fill.data.energy = 120
    fill.data.color = (0.35, 0.65, 1.0)

    # Camera.
    bpy.ops.object.camera_add(location=(5.8, -8.5, 3.4))
    camera = bpy.context.object
    camera.name = "Camera"
    camera.data.lens = 42
    look_at(camera, (0, 0, 2.0))
    bpy.context.scene.camera = camera

    scene = bpy.context.scene
    scene.render.engine = "CYCLES"
    scene.cycles.samples = 64
    scene.cycles.use_denoising = True
    scene.render.resolution_x = args.width
    scene.render.resolution_y = args.height
    scene.render.resolution_percentage = 100
    scene.render.image_settings.file_format = "PNG"
    scene.render.filepath = os.path.abspath(args.output)

    world = bpy.data.worlds["World"] if "World" in bpy.data.worlds else bpy.data.worlds.new("World")
    scene.world = world
    world.use_nodes = True
    world.node_tree.nodes["Background"].inputs[0].default_value = (0.015, 0.02, 0.035, 1)
    world.node_tree.nodes["Background"].inputs[1].default_value = 0.55

    bpy.ops.render.render(write_still=True)
    print(f"JANUS_RENDER_OK {scene.render.filepath}")


if __name__ == "__main__":
    main()
