class_name Battle
extends Node3D
## Real-time 3D battle fought on one campaign tile.
##
## configure(setup) before adding to the tree. setup:
##   terrain, has_city, title, seed,
##   sides: [{name, units: Array[UnitData], human: bool, shade, attacker}, ...]
## Emits battle_finished({winner_side, survivors: Array[int] unit ids}).

signal battle_finished(result: Dictionary)

const FIELD := 200.0
const CELL := 2.0
const GRID := 100  # FIELD / CELL
const DEPLOY_Z := 72.0
const LAYER_OBSTACLE := 2
const LAYER_FORT := 4
const WALLS_PER_SIDE := 4
const BUILD_RADIUS := 30.0

var setup := {}
var units: Array[BattleUnit] = []
var human_side := -1
var finished := false
var winner_side := -1
var walls_left: Array[int] = []
var astar := AStarGrid2D.new()
var rng := RandomNumberGenerator.new()
var cam: RTSCamera
var hud: BattleHUD
## Set true by tests to skip the result screen.
var auto_finish := false

var selected: Array[BattleUnit] = []
var mode := ""  # "", "attack_move", "attack_ground", "build"
var _ai_timer := 0.0
var _effects: Node3D
var _drag_start := Vector2.ZERO
var _dragging := false


func configure(s: Dictionary) -> void:
	setup = s


func _ready() -> void:
	if setup.is_empty():
		setup = demo_setup()
	rng.seed = int(setup.get("seed", 1))
	for i in setup.sides.size():
		walls_left.append(WALLS_PER_SIDE)
		if setup.sides[i].human and human_side < 0:
			human_side = i
	if human_side < 0:
		auto_finish = true
	Gfx.make_environment(self, 0.75)
	_effects = Node3D.new()
	add_child(_effects)
	_build_ground()
	_setup_grid()
	if not setup.get("no_obstacles", false):
		_build_obstacles()
	_spawn_armies()
	cam = RTSCamera.new()
	cam.distance = 50.0
	cam.min_distance = 15.0
	cam.max_distance = 160.0
	cam.pitch_deg = 52.0
	cam.bounds = Rect2(-FIELD * 0.5, -FIELD * 0.5, FIELD, FIELD)
	add_child(cam)
	var my_side := maxi(human_side, 0)
	var z := DEPLOY_Z * (1.0 if my_side == 0 else -1.0)
	cam.focus(Vector3(0, 0, z * 0.75))
	if my_side == 1:
		cam.yaw = PI
	hud = BattleHUD.new()
	hud.battle = self
	add_child(hud)
	# AI defenders dig in.
	for i in setup.sides.size():
		if i != human_side and not setup.sides[i].get("attacker", false):
			_ai_build_walls(i)


static func demo_setup() -> Dictionary:
	var a: Array[UnitData] = []
	var b: Array[UnitData] = []
	var id := 1
	for t in ["infantry", "infantry", "infantry", "tank", "artillery"]:
		a.append(UnitData.create(id, t))
		id += 1
		b.append(UnitData.create(id, t))
		id += 1
	return {"terrain": Terrain.Type.GRASSLAND, "has_city": false, "title": "Skirmish", "seed": 3,
		"sides": [
			{"name": "You", "units": a, "human": true, "shade": 0.97, "attacker": true},
			{"name": "CPU", "units": b, "human": false, "shade": 0.06, "attacker": false}]}


# --- Field -----------------------------------------------------------------

func _build_ground() -> void:
	var shade: float = {Terrain.Type.GRASSLAND: 0.5, Terrain.Type.FOREST: 0.44,
		Terrain.Type.MOUNTAIN: 0.56, Terrain.Type.DESERT: 0.62}.get(setup.terrain, 0.5)
	var mi := MeshInstance3D.new()
	var pm := PlaneMesh.new()
	pm.size = Vector2(FIELD + 120, FIELD + 120)
	mi.mesh = pm
	mi.material_override = Gfx.mat(shade - 0.08)
	mi.position.y = -0.02
	add_child(mi)
	var field := MeshInstance3D.new()
	var fm := PlaneMesh.new()
	fm.size = Vector2(FIELD, FIELD)
	field.mesh = fm
	field.material_override = Gfx.mat(shade)
	add_child(field)


func _setup_grid() -> void:
	astar.region = Rect2i(0, 0, GRID, GRID)
	astar.cell_size = Vector2(CELL, CELL)
	astar.diagonal_mode = AStarGrid2D.DIAGONAL_MODE_ONLY_IF_NO_OBSTACLES
	astar.update()


func world_to_cell(p: Vector3) -> Vector2i:
	return Vector2i(
		clampi(int(floor((p.x + FIELD * 0.5) / CELL)), 0, GRID - 1),
		clampi(int(floor((p.z + FIELD * 0.5) / CELL)), 0, GRID - 1))


func cell_to_world(c: Vector2i) -> Vector3:
	return Vector3((c.x + 0.5) * CELL - FIELD * 0.5, 0, (c.y + 0.5) * CELL - FIELD * 0.5)


func _block_area(center: Vector3, half_extents: Vector2, rot := 0.0) -> void:
	var r := maxf(half_extents.x, half_extents.y) + CELL
	var basis := Basis(Vector3.UP, -rot)
	var c0 := world_to_cell(center - Vector3(r, 0, r))
	var c1 := world_to_cell(center + Vector3(r, 0, r))
	for x in range(c0.x, c1.x + 1):
		for y in range(c0.y, c1.y + 1):
			var local := basis * (cell_to_world(Vector2i(x, y)) - center)
			if absf(local.x) <= half_extents.x + CELL * 0.6 and absf(local.z) <= half_extents.y + CELL * 0.6:
				astar.set_point_solid(Vector2i(x, y), true)


func _add_obstacle(shape_size: Vector3, pos: Vector3, rot: float, visual: Node3D, layer: int) -> StaticBody3D:
	var sb := StaticBody3D.new()
	sb.collision_layer = layer
	sb.collision_mask = 0
	var cs := CollisionShape3D.new()
	var bs := BoxShape3D.new()
	bs.size = shape_size
	cs.shape = bs
	cs.position.y = shape_size.y * 0.5
	sb.add_child(cs)
	sb.add_child(visual)
	sb.position = pos
	sb.rotation.y = rot
	add_child(sb)
	_block_area(pos, Vector2(shape_size.x, shape_size.z) * 0.5, rot)
	return sb


func _free_spot(margin: float) -> Vector3:
	for _i in 50:
		var p := Vector3(rng.randf_range(-FIELD * 0.47, FIELD * 0.47), 0,
				rng.randf_range(-FIELD * 0.47, FIELD * 0.47))
		if absf(p.z) > DEPLOY_Z - 14.0 - margin:
			continue
		return p
	return Vector3.ZERO


func _build_obstacles() -> void:
	var trees := 8
	var rocks := 6
	var buildings := 0
	match setup.terrain:
		Terrain.Type.FOREST:
			trees = 80
			rocks = 4
		Terrain.Type.MOUNTAIN:
			trees = 6
			rocks = 30
		Terrain.Type.DESERT:
			trees = 0
			rocks = 12
	if setup.get("has_city", false):
		buildings = 14
	for i in trees:
		var p := _free_spot(2)
		var h := rng.randf_range(5.0, 8.0)
		var v := Node3D.new()
		v.add_child(Gfx.cylinder(0.3, 0.35, h * 0.4, 0.35, 6, Vector3(0, h * 0.2, 0)))
		v.add_child(Gfx.cylinder(0.0, 1.8, h * 0.75, 0.42, 7, Vector3(0, h * 0.4 + h * 0.375, 0)))
		_add_obstacle(Vector3(1.6, h, 1.6), p, 0.0, v, LAYER_OBSTACLE)
	for i in rocks:
		var p := _free_spot(5)
		var size := Vector3(rng.randf_range(3, 8), rng.randf_range(2.5, 6), rng.randf_range(3, 8))
		if setup.terrain == Terrain.Type.DESERT:
			size = Vector3(rng.randf_range(8, 16), rng.randf_range(2.2, 3.0), rng.randf_range(4, 6))
		var shade := 0.82 if setup.terrain == Terrain.Type.DESERT else 0.5
		var rot := rng.randf() * PI
		var v := Gfx.box(size, shade, Vector3(0, size.y * 0.5, 0))
		_add_obstacle(size, p, rot, v, LAYER_OBSTACLE)
	for i in buildings:
		var p := Vector3(rng.randf_range(-45, 45), 0, rng.randf_range(-35, 35))
		var size := Vector3(rng.randf_range(6, 12), rng.randf_range(5, 14), rng.randf_range(6, 12))
		var v := Gfx.box(size, 0.93, Vector3(0, size.y * 0.5, 0))
		_add_obstacle(size, p, rng.randi_range(0, 3) * PI * 0.5, v, LAYER_OBSTACLE)


func _spawn_armies() -> void:
	for side in setup.sides.size():
		var s: Dictionary = setup.sides[side]
		var list: Array = s.units.duplicate()
		# Tanks in front, infantry in the middle, artillery at the back.
		var order := {"tank": 0, "infantry": 1, "artillery": 2}
		list.sort_custom(func(a: UnitData, b: UnitData) -> bool:
			return order.get(a.type_id, 1) < order.get(b.type_id, 1))
		var dir := 1.0 if side == 0 else -1.0
		var per_row := 8
		for i in list.size():
			var row := i / per_row
			var col := i % per_row
			var count_in_row := mini(per_row, list.size() - row * per_row)
			var x := (col - (count_in_row - 1) * 0.5) * 9.0
			var z := dir * (DEPLOY_Z - 12.0 + row * 8.0)
			var u := BattleUnit.new()
			u.setup(self, list[i], side, s.shade)
			u.name = "Unit_%d" % list[i].id
			add_child(u)
			u.global_position = Vector3(x, 0, z)
			u.body.rotation.y = 0.0 if side == 0 else PI
			units.append(u)


# --- Queries used by units ---------------------------------------------------

func alive_units(side: int) -> Array[BattleUnit]:
	var out: Array[BattleUnit] = []
	for u in units:
		if u.alive and u.side == side:
			out.append(u)
	return out


func enemies_of(side: int) -> Array[BattleUnit]:
	var out: Array[BattleUnit] = []
	for u in units:
		if u.alive and u.side != side:
			out.append(u)
	return out


func has_los(from: BattleUnit, to: BattleUnit) -> bool:
	var space := get_world_3d().direct_space_state
	var q := PhysicsRayQueryParameters3D.create(
		from.global_position + Vector3(0, 1.6, 0), to.global_position + Vector3(0, 1.6, 0),
		LAYER_OBSTACLE)
	return space.intersect_ray(q).is_empty()


func find_path(from: Vector3, to: Vector3) -> PackedVector3Array:
	var a := _nearest_open(world_to_cell(from))
	var b := _nearest_open(world_to_cell(to))
	var ids := astar.get_id_path(a, b, true)
	var out := PackedVector3Array()
	for i in range(1, ids.size()):
		out.append(cell_to_world(ids[i]))
	if not out.is_empty() and b == world_to_cell(to):
		out[out.size() - 1] = Vector3(clampf(to.x, -FIELD * 0.5, FIELD * 0.5), 0,
				clampf(to.z, -FIELD * 0.5, FIELD * 0.5))
	return out


func _nearest_open(c: Vector2i) -> Vector2i:
	if not astar.is_point_solid(c):
		return c
	for r in range(1, 12):
		for dx in range(-r, r + 1):
			for dy in range(-r, r + 1):
				var n := c + Vector2i(dx, dy)
				if astar.is_in_boundsv(n) and not astar.is_point_solid(n):
					return n
	return c


# --- Combat ----------------------------------------------------------------

func fire_direct(shooter: BattleUnit, w: WeaponDef, target: BattleUnit) -> void:
	var from := shooter.global_position + Vector3(0, 1.2, 0)
	var to := target.global_position + Vector3(0, 0.8, 0)
	var d := from.distance_to(to)
	var hit_chance := w.accuracy * (1.0 - 0.5 * clampf(d / w.range, 0.0, 1.0))
	var hit := rng.randf() < hit_chance
	if not hit:
		to += Vector3(rng.randf_range(-3, 3), 0, rng.randf_range(-3, 3))
	_spawn_tracer(from, to, w.damage > 20.0)
	if hit:
		var dmg := w.damage
		if in_cover(shooter, target):
			dmg *= 0.4
		target.take_damage(dmg)


## True if a fortification sits between shooter and target, close to target.
func in_cover(shooter: BattleUnit, target: BattleUnit) -> bool:
	var space := get_world_3d().direct_space_state
	# Cast from the target outwards so the nearest wall to the target is found.
	var q := PhysicsRayQueryParameters3D.create(
		target.global_position + Vector3(0, 0.6, 0), shooter.global_position + Vector3(0, 0.6, 0),
		LAYER_FORT)
	var hit := space.intersect_ray(q)
	return not hit.is_empty() and (hit.position as Vector3).distance_to(target.global_position) < 5.0


func fire_indirect(shooter: BattleUnit, w: WeaponDef, point: Vector3) -> void:
	var scatter := (1.0 - w.accuracy) * 14.0
	var land := point + Vector3(rng.randf_range(-scatter, scatter), 0, rng.randf_range(-scatter, scatter))
	land.y = 0
	var from := shooter.global_position + Vector3(0, 2.0, 0)
	var flight := maxf(0.6, from.distance_to(land) / w.projectile_speed)
	var shell := Gfx.cylinder(0.25, 0.25, 0.6, 0.1, 6)
	_effects.add_child(shell)
	shell.global_position = from
	var apex := maxf(10.0, from.distance_to(land) * 0.35)
	var tw := create_tween()
	tw.tween_method(func(t: float) -> void:
		if is_instance_valid(shell):
			shell.global_position = from.lerp(land, t) + Vector3(0, 4.0 * apex * t * (1.0 - t), 0),
		0.0, 1.0, flight)
	tw.tween_callback(func() -> void:
		if is_instance_valid(shell):
			shell.queue_free()
		_explode(land, w, shooter.side))


func _explode(p: Vector3, w: WeaponDef, side: int) -> void:
	if finished:
		return
	for e in enemies_of(side):
		var d := e.global_position.distance_to(p)
		if d <= w.splash_radius:
			e.take_damage(w.damage * (1.0 - 0.6 * d / w.splash_radius))
	var boom := MeshInstance3D.new()
	var sm := SphereMesh.new()
	sm.radius = 1.0
	sm.height = 2.0
	boom.mesh = sm
	boom.material_override = Gfx.mat(0.15, true, 0.6)
	_effects.add_child(boom)
	boom.global_position = p
	var tw := boom.create_tween()
	tw.tween_property(boom, "scale", Vector3.ONE * w.splash_radius, 0.35)
	tw.tween_callback(boom.queue_free)


func _spawn_tracer(from: Vector3, to: Vector3, heavy: bool) -> void:
	var len := from.distance_to(to)
	if len < 0.1:
		return
	var t := Gfx.box(Vector3(0.12 if heavy else 0.05, 0.12 if heavy else 0.05, len), 0.08)
	t.material_override = Gfx.mat(0.08, true)
	_effects.add_child(t)
	t.look_at_from_position((from + to) * 0.5, to, Vector3.UP)
	get_tree().create_timer(0.08 if not heavy else 0.15, false).timeout.connect(t.queue_free)


func on_unit_died(u: BattleUnit) -> void:
	selected.erase(u)
	_check_end()


func _check_end() -> void:
	if finished:
		return
	var alive_sides: Array[int] = []
	for i in setup.sides.size():
		if not alive_units(i).is_empty():
			alive_sides.append(i)
	if alive_sides.size() > 1:
		return
	finished = true
	# If everyone died at once the defender holds the tile.
	winner_side = alive_sides[0] if alive_sides.size() == 1 else _defender_side()
	if auto_finish:
		_emit_result.call_deferred()
	else:
		hud.show_result(winner_side == human_side)


func _defender_side() -> int:
	for i in setup.sides.size():
		if not setup.sides[i].get("attacker", false):
			return i
	return setup.sides.size() - 1


func result() -> Dictionary:
	var survivors: Array[int] = []
	for u in units:
		if u.alive:
			survivors.append(u.data.id)
	return {"winner_side": winner_side, "survivors": survivors}


func _emit_result() -> void:
	battle_finished.emit(result())


func continue_after_result() -> void:
	_emit_result()


## Ends the battle as a loss for the human (retreat = army destroyed).
func retreat() -> void:
	if finished or human_side < 0:
		return
	for u in alive_units(human_side):
		u.alive = false
	finished = true
	winner_side = 1 - human_side if setup.sides.size() == 2 else _defender_side()
	_emit_result()


# --- Fortifications ----------------------------------------------------------

func can_build_at(side: int, p: Vector3) -> String:
	if walls_left[side] <= 0:
		return "No fortifications left"
	if absf(p.x) > FIELD * 0.48 or absf(p.z) > FIELD * 0.48:
		return "Outside the battlefield"
	for u in alive_units(side):
		if u.type.can_build_fortifications and u.global_position.distance_to(p) <= BUILD_RADIUS:
			return ""
	return "Must be within %d m of your infantry" % int(BUILD_RADIUS)


func build_wall(side: int, p: Vector3, yaw: float) -> bool:
	if can_build_at(side, p) != "":
		return false
	walls_left[side] -= 1
	var size := Vector3(7.0, 1.3, 1.0)
	var v := Node3D.new()
	v.add_child(Gfx.box(size, 0.45, Vector3(0, size.y * 0.5, 0)))
	for i in 4:
		v.add_child(Gfx.box(Vector3(1.5, 0.35, 1.1), 0.52, Vector3(-2.6 + i * 1.75, size.y + 0.17, 0)))
	var wall := _add_obstacle(size, Vector3(p.x, 0, p.z), yaw, v, LAYER_FORT)
	wall.name = "Wall"
	return true


func _ai_build_walls(side: int) -> void:
	var inf := alive_units(side).filter(func(u: BattleUnit) -> bool: return u.type.can_build_fortifications)
	var forward := 1.0 if side == 1 else -1.0
	for i in mini(2, inf.size()):
		var u: BattleUnit = inf[i]
		build_wall(side, u.global_position + Vector3(0, 0, forward * 5.0), 0.0)


# --- AI ----------------------------------------------------------------------

func _physics_process(delta: float) -> void:
	if finished:
		return
	_separate(delta)
	_ai_timer -= delta
	if _ai_timer <= 0.0:
		_ai_timer = 1.5
		for i in setup.sides.size():
			if i != human_side:
				_ai_think(i)


func _ai_think(side: int) -> void:
	var enemies := enemies_of(side)
	if enemies.is_empty():
		return
	for u in alive_units(side):
		if u.order == BattleUnit.Order.ATTACK and u.order_target and u.order_target.alive:
			continue
		var best: BattleUnit = null
		var best_d := INF
		for e in enemies:
			var d := u.global_position.distance_to(e.global_position)
			if d < best_d:
				best_d = d
				best = e
		u.command_attack(best)


## Keeps units from stacking on top of each other.
func _separate(delta: float) -> void:
	var list := units.filter(func(u: BattleUnit) -> bool: return u.alive)
	for i in list.size():
		var a: BattleUnit = list[i]
		for j in range(i + 1, list.size()):
			var b: BattleUnit = list[j]
			var min_d := a.radius() + b.radius()
			var off := b.global_position - a.global_position
			off.y = 0
			var d := off.length()
			if d < min_d and d > 0.001:
				var push := off / d * (min_d - d) * minf(1.0, delta * 4.0) * 0.5
				a.global_position -= push
				b.global_position += push


# --- Player input ------------------------------------------------------------

func _unhandled_input(event: InputEvent) -> void:
	if finished or human_side < 0:
		return
	if event is InputEventMouseButton:
		var mb := event as InputEventMouseButton
		if mb.button_index == MOUSE_BUTTON_LEFT:
			if mb.pressed:
				if mode != "":
					_apply_mode(mb.position, mb.shift_pressed)
				else:
					_drag_start = mb.position
					_dragging = true
			elif _dragging:
				_dragging = false
				if _drag_start.distance_to(mb.position) > 8.0:
					box_select(Rect2(_drag_start, Vector2.ZERO).expand(mb.position), mb.shift_pressed)
				else:
					click_select(mb.position, mb.shift_pressed)
		elif mb.button_index == MOUSE_BUTTON_RIGHT and mb.pressed:
			if mode != "":
				mode = ""
			else:
				right_click(mb.position)
	elif event is InputEventKey and event.pressed and not event.echo:
		var k := event as InputEventKey
		match k.keycode:
			KEY_H:
				for u in selected:
					u.command_halt()
			KEY_F:
				if not selected.is_empty():
					mode = "attack_move"
			KEY_G:
				if selected.any(func(u: BattleUnit) -> bool: return u.has_indirect()):
					mode = "attack_ground"
			KEY_B:
				mode = "build"
			KEY_ESCAPE:
				if mode != "":
					mode = ""
				else:
					set_selection([])
			KEY_A:
				if k.ctrl_pressed or k.meta_pressed:
					set_selection(alive_units(human_side))


func is_dragging() -> bool:
	return _dragging


func drag_rect(mouse: Vector2) -> Rect2:
	return Rect2(_drag_start, Vector2.ZERO).expand(mouse)


func screen_pos(u: BattleUnit) -> Variant:
	var p := u.global_position + Vector3(0, 1.0, 0)
	if cam.camera.is_position_behind(p):
		return null
	return cam.camera.unproject_position(p)


func unit_at_screen(pos: Vector2, side_filter: int, enemy: bool) -> BattleUnit:
	var best: BattleUnit = null
	var best_d := 36.0
	for u in units:
		if not u.alive:
			continue
		if enemy and u.side == side_filter:
			continue
		if not enemy and u.side != side_filter:
			continue
		var sp: Variant = screen_pos(u)
		if sp == null:
			continue
		var d: float = (sp as Vector2).distance_to(pos)
		if d < best_d:
			best_d = d
			best = u
	return best


func set_selection(list: Array) -> void:
	for u in selected:
		if is_instance_valid(u):
			u.set_selected(false)
	selected.clear()
	for u in list:
		if u.alive and u.side == human_side:
			selected.append(u)
			u.set_selected(true)


func click_select(pos: Vector2, add: bool) -> void:
	var u := unit_at_screen(pos, human_side, false)
	var list: Array = selected.duplicate() if add else []
	if u:
		if u in list:
			list.erase(u)
		else:
			list.append(u)
	set_selection(list)


func box_select(rect: Rect2, add: bool) -> void:
	var list: Array = selected.duplicate() if add else []
	for u in alive_units(human_side):
		var sp: Variant = screen_pos(u)
		if sp != null and rect.has_point(sp) and not u in list:
			list.append(u)
	set_selection(list)


func right_click(pos: Vector2) -> void:
	if selected.is_empty():
		return
	var enemy := unit_at_screen(pos, human_side, true)
	if enemy:
		for u in selected:
			u.command_attack(enemy)
		return
	var gp: Variant = cam.ground_point(pos)
	if gp != null:
		_formation_order(gp, func(u: BattleUnit, p: Vector3) -> void: u.command_move(p))


func _formation_order(center: Vector3, cb: Callable) -> void:
	var n := selected.size()
	var per_row := ceili(sqrt(n * 2.0))
	var right := cam.camera.global_transform.basis.x
	right.y = 0
	right = right.normalized()
	var back := right.cross(Vector3.UP)
	for i in n:
		var row := i / per_row
		var col := i % per_row
		var in_row := mini(per_row, n - row * per_row)
		var p := center + right * (col - (in_row - 1) * 0.5) * 7.0 - back * row * 7.0
		cb.call(selected[i], p)


func _apply_mode(pos: Vector2, keep: bool) -> void:
	var gp: Variant = cam.ground_point(pos)
	if gp == null:
		return
	match mode:
		"attack_move":
			_formation_order(gp, func(u: BattleUnit, p: Vector3) -> void: u.command_attack_move(p))
		"attack_ground":
			for u in selected:
				if u.has_indirect():
					u.command_attack_ground(gp)
		"build":
			var right := cam.camera.global_transform.basis.x
			var yaw := atan2(-right.z, right.x)
			var why := can_build_at(human_side, gp)
			if why != "":
				hud.flash(why)
			else:
				build_wall(human_side, gp, yaw)
	if not keep or (mode == "build" and walls_left[human_side] <= 0):
		mode = ""
