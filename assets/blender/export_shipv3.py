"""Export the "ShipV3" collection to a .glb for Godot.

Run inside Blender with typhoon.blend open. Hidden objects (the ladder volume)
are left out. Everything you can stand on or bump into is exported with a
"-col" name suffix so Godot builds colliders on import: the chassis, the glass,
the station consoles and the reactor. Door leaves keep plain names (no collision; the game
slides them by their "open_offset" custom property), as do the thrusters and
the light-spot empties ("Light_*", "ThrusterLight_*").
"""
import os
import bpy

OUT = os.path.normpath(os.path.join(os.path.dirname(bpy.data.filepath), "..", "models", "shipv3", "shipv3.glb"))

ship = bpy.data.collections["ShipV3"]
# A mesh being edited only shows its changes to the exporter once they are written back.
for o in bpy.context.objects_in_mode if bpy.context.mode == 'EDIT_MESH' else []:
    o.update_from_editmode()
solid = [o for o in ship.all_objects
         if o.type == 'MESH' and not o.name.startswith(("Door_", "Thruster")) and not o.name.endswith("-col")]

tagged = []
for o in solid:
    tagged.append((o, o.name))
    o.name = o.name + "-col"

os.makedirs(os.path.dirname(OUT), exist_ok=True)
try:
    bpy.ops.export_scene.gltf(
        filepath=OUT,
        export_format='GLB',
        collection="ShipV3",
        use_visible=True,
        export_yup=True,
        export_apply=True,
        export_extras=True,
        export_hierarchy_full_collections=True,
        export_animations=False,
        export_cameras=False,
        export_lights=False,
    )
finally:
    for o, name in tagged:
        o.name = name

result = {"file": OUT, "bytes": os.path.getsize(OUT), "colliders": [n for _, n in tagged],
          "exported_objects": len([o for o in ship.all_objects if o.visible_get()])}
