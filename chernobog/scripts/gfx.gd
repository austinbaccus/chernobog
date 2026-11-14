class_name Gfx
extends RefCounted
## Shared grayscale materials and procedural meshes.

static var _mats := {}


## Cached material for a gray shade (0 = black, 1 = white).
static func mat(shade: float, unshaded := false, alpha := 1.0) -> StandardMaterial3D:
	var key := "%.3f|%s|%.2f" % [shade, unshaded, alpha]
	if _mats.has(key):
		return _mats[key]
	var m := StandardMaterial3D.new()
	m.albedo_color = Color(shade, shade, shade, alpha)
	m.roughness = 0.9
	if unshaded:
		m.shading_mode = BaseMaterial3D.SHADING_MODE_UNSHADED
	if alpha < 1.0:
		m.transparency = BaseMaterial3D.TRANSPARENCY_ALPHA
		m.cull_mode = BaseMaterial3D.CULL_DISABLED
	_mats[key] = m
	return m


static func box(size: Vector3, shade: float, pos := Vector3.ZERO) -> MeshInstance3D:
	var mi := MeshInstance3D.new()
	var bm := BoxMesh.new()
	bm.size = size
	mi.mesh = bm
	mi.material_override = mat(shade)
	mi.position = pos
	return mi


static func cylinder(top: float, bottom: float, h: float, shade: float,
		segments := 12, pos := Vector3.ZERO) -> MeshInstance3D:
	var mi := MeshInstance3D.new()
	var cm := CylinderMesh.new()
	cm.top_radius = top
	cm.bottom_radius = bottom
	cm.height = h
	cm.radial_segments = segments
	cm.rings = 1
	mi.mesh = cm
	mi.material_override = mat(shade)
	mi.position = pos
	return mi


## Flat hexagon outline (pointy-top) between two radii, lying on y = 0.
static func hex_ring_mesh(inner: float, outer: float) -> ArrayMesh:
	var ci := Hex.corners(inner)
	var co := Hex.corners(outer)
	var verts := PackedVector3Array()
	for i in 6:
		var j := (i + 1) % 6
		verts.append_array([co[i], co[j], ci[i], ci[i], co[j], ci[j]])
	return _flat_mesh(verts)


## Filled flat hexagon lying on y = 0.
static func hex_fill_mesh(radius: float) -> ArrayMesh:
	var c := Hex.corners(radius)
	var verts := PackedVector3Array()
	for i in 6:
		verts.append_array([Vector3.ZERO, c[i], c[(i + 1) % 6]])
	return _flat_mesh(verts)


static func _flat_mesh(verts: PackedVector3Array) -> ArrayMesh:
	var normals := PackedVector3Array()
	normals.resize(verts.size())
	normals.fill(Vector3.UP)
	var arrays := []
	arrays.resize(Mesh.ARRAY_MAX)
	arrays[Mesh.ARRAY_VERTEX] = verts
	arrays[Mesh.ARRAY_NORMAL] = normals
	var m := ArrayMesh.new()
	m.add_surface_from_arrays(Mesh.PRIMITIVE_TRIANGLES, arrays)
	return m


## Standard lighting + background for both game levels.
static func make_environment(parent: Node, bg_shade := 0.86) -> void:
	var env := Environment.new()
	env.background_mode = Environment.BG_COLOR
	env.background_color = Color(bg_shade, bg_shade, bg_shade)
	env.ambient_light_source = Environment.AMBIENT_SOURCE_COLOR
	env.ambient_light_color = Color(1, 1, 1)
	env.ambient_light_energy = 0.55
	env.tonemap_mode = Environment.TONE_MAPPER_LINEAR
	var we := WorldEnvironment.new()
	we.environment = env
	parent.add_child(we)
	var sun := DirectionalLight3D.new()
	sun.rotation_degrees = Vector3(-55, -35, 0)
	sun.light_energy = 0.85
	sun.shadow_enabled = true
	parent.add_child(sun)


## Opaque dark panel style for HUD panels.
static func panel_style(alpha := 0.94) -> StyleBoxFlat:
	var sb := StyleBoxFlat.new()
	sb.bg_color = Color(0.13, 0.13, 0.13, alpha)
	sb.set_content_margin_all(8)
	sb.set_corner_radius_all(3)
	return sb
