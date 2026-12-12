"""Export the "Ship" collection to a .glb for Godot.

Run inside Blender with typhoon.blend open. Static geometry is exported with a
"-col" name suffix so Godot builds walkable colliders on import. Door leaves keep
plain names so they stay separate, animatable nodes without collision. Hatches
are solid (you stand on them in the ladder shafts). Invisible ramps ("-colonly")
are laid over every stair flight and step.
"""
import os
import bpy
import bmesh

OUT = os.path.normpath(os.path.join(os.path.dirname(bpy.data.filepath), "..", "models", "ship", "ship.glb"))

ship = bpy.data.collections["Ship"]
interior = bpy.data.collections["Ship_Interior"]

# ---- stair ramps (collision only) -------------------------------------------------
ramps = bpy.data.collections.get("Ship_Collision")
if ramps is None:
    ramps = bpy.data.collections.new("Ship_Collision")
    interior.children.link(ramps)
for o in list(ramps.objects):
    me = o.data
    bpy.data.objects.remove(o, do_unlink=True)
    if me.users == 0:
        bpy.data.meshes.remove(me)

def ramp(name, x0, x1, ya, za, yb, zb, t=0.12):
    """Thin sloped slab from (ya, za) to (yb, zb), spanning x0..x1."""
    bm = bmesh.new()
    v = [bm.verts.new(p) for p in ((x0, ya, za), (x1, ya, za), (x1, yb, zb), (x0, yb, zb),
                                   (x0, ya, za - t), (x1, ya, za - t), (x1, yb, zb - t), (x0, yb, zb - t))]
    for f in ((0, 1, 2, 3), (7, 6, 5, 4), (0, 4, 5, 1), (1, 5, 6, 2), (2, 6, 7, 3), (3, 7, 4, 0)):
        bm.faces.new([v[i] for i in f])
    bmesh.ops.recalc_face_normals(bm, faces=bm.faces)
    me = bpy.data.meshes.new(name)
    bm.to_mesh(me)
    bm.free()
    o = bpy.data.objects.new(name, me)
    o.display_type = 'WIRE'
    ramps.objects.link(o)

# Each ramp runs through the step nosings, so it starts one tread before the first riser.
for zf, nm in ((-2.0, "Deck3_to_Deck2"), (1.5, "Deck2_to_Deck1")):
    ramp(f"StairRamp_{nm}_Lower-colonly", 0.1, 1.4, -12.44, zf, -16.04, zf + 1.75)
    ramp(f"StairRamp_{nm}_Upper-colonly", -1.4, -0.1, -16.76, zf + 1.75, -13.16, zf + 3.5)
ramp("StairRamp_Observation-colonly", -0.8, 0.8, 73.4, 1.5, 77.32, -1.0)
ramp("StairRamp_UpperBridge_AftPlatform-colonly", -1.0, 1.0, -11.3, 14.05, -12.0, 14.35)

# ---- tag static geometry for collision, export, then restore names ---------------
doors = bpy.data.collections["Ship_Doors"]
tagged = []
for o in interior.all_objects:
    if o.name.endswith(("-col", "-colonly")):
        continue
    if o.name in doors.objects and not o.name.endswith("_Frame") and not o.name.startswith("Hatch_"):
        continue                                   # door leaves: no collision
    tagged.append((o, o.name))
    o.name = o.name + "-col"

os.makedirs(os.path.dirname(OUT), exist_ok=True)
try:
    bpy.ops.export_scene.gltf(
        filepath=OUT,
        export_format='GLB',
        collection="Ship",
        export_yup=True,
        export_apply=True,
        export_hierarchy_full_collections=True,
        export_animations=False,
        export_cameras=False,
        export_lights=False,
    )
finally:
    for o, name in tagged:
        o.name = name

result = {"file": OUT, "bytes": os.path.getsize(OUT), "colliders": len(tagged) + len(ramps.objects),
          "exported_objects": len(ship.all_objects)}
