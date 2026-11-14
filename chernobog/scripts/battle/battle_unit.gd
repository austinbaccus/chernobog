class_name BattleUnit
extends Node3D
## A unit on the battlefield. Made of one or more member objects (e.g. a
## squad of four infantry). Carries any number of weapons, each with its
## own cooldown, and follows orders: move, attack, attack-move, fire at
## ground, halt.

enum Order { IDLE, MOVE, ATTACK, ATTACK_MOVE, ATTACK_GROUND }

var battle: Node  # battle.gd
var data: UnitData
var type: UnitTypeDef
var side := 0
var health := 100.0
var max_health := 100.0
var weapons: Array[WeaponDef] = []
var cooldowns: Array[float] = []
var alive := true

var order: Order = Order.IDLE
var order_target: BattleUnit = null
var order_point := Vector3.ZERO
var path := PackedVector3Array()
var path_i := 0
var _repath_timer := 0.0
var _engaged := false

var body: Node3D
var members: Array[Node3D] = []
var selection_ring: MeshInstance3D


func setup(p_battle: Node, p_data: UnitData, p_side: int, shade: float) -> void:
	battle = p_battle
	data = p_data
	type = p_data.type()
	side = p_side
	max_health = type.max_health
	health = max_health
	weapons = p_data.weapons()
	for w in weapons:
		cooldowns.append(randf() * w.cooldown)
	body = Node3D.new()
	add_child(body)
	_build_members(shade)
	selection_ring = MeshInstance3D.new()
	var tm := TorusMesh.new()
	tm.inner_radius = radius() + 0.4
	tm.outer_radius = radius() + 0.7
	tm.rings = 24
	selection_ring.mesh = tm
	selection_ring.material_override = Gfx.mat(1.0, true)
	selection_ring.position.y = 0.05
	selection_ring.visible = false
	add_child(selection_ring)


func _build_members(shade: float) -> void:
	var s := type.member_size
	match type.id:
		"infantry":
			var offsets := [Vector3(-0.9, 0, -0.6), Vector3(0.9, 0, -0.6),
					Vector3(-0.9, 0, 0.8), Vector3(0.9, 0, 0.8)]
			for i in type.member_count:
				var m := Gfx.box(s, shade, offsets[i % offsets.size()] + Vector3(0, s.y * 0.5, 0))
				body.add_child(m)
				members.append(m)
		"tank":
			var hull := Node3D.new()
			hull.add_child(Gfx.box(s, shade, Vector3(0, s.y * 0.5, 0)))
			hull.add_child(Gfx.box(Vector3(1.8, 0.7, 2.0), shade * 0.9 + 0.05, Vector3(0, s.y + 0.35, 0.2)))
			hull.add_child(Gfx.box(Vector3(0.25, 0.25, 2.6), shade * 0.9 + 0.05, Vector3(0, s.y + 0.4, -1.9)))
			body.add_child(hull)
			members.append(hull)
		"artillery":
			var gun := Node3D.new()
			gun.add_child(Gfx.box(s, shade, Vector3(0, s.y * 0.5, 0)))
			var barrel := Gfx.box(Vector3(0.3, 0.3, 3.6), shade * 0.9 + 0.05, Vector3(0, s.y + 0.8, -1.4))
			barrel.rotation_degrees.x = 25
			gun.add_child(barrel)
			body.add_child(gun)
			members.append(gun)
		_:
			for i in type.member_count:
				var m := Gfx.box(s, shade, Vector3(i * (s.x + 0.5), s.y * 0.5, 0))
				body.add_child(m)
				members.append(m)


func radius() -> float:
	return 2.0 if type.id == "infantry" else maxf(type.member_size.x, type.member_size.z) * 0.6


func set_selected(on: bool) -> void:
	selection_ring.visible = on


func has_indirect() -> bool:
	for w in weapons:
		if w.indirect:
			return true
	return false


func max_range() -> float:
	var r := 0.0
	for w in weapons:
		r = maxf(r, w.range)
	return r


# --- Orders ----------------------------------------------------------------

func command_move(p: Vector3) -> void:
	order = Order.MOVE
	order_target = null
	order_point = p
	_set_path(p)


func command_attack(target: BattleUnit) -> void:
	order = Order.ATTACK
	order_target = target
	_repath_timer = 0.0
	path = PackedVector3Array()


func command_attack_move(p: Vector3) -> void:
	order = Order.ATTACK_MOVE
	order_target = null
	order_point = p
	_set_path(p)


func command_attack_ground(p: Vector3) -> void:
	if not has_indirect():
		return
	order = Order.ATTACK_GROUND
	order_target = null
	order_point = p
	path = PackedVector3Array()


func command_halt() -> void:
	order = Order.IDLE
	order_target = null
	path = PackedVector3Array()


func _set_path(p: Vector3) -> void:
	path = battle.find_path(global_position, p)
	path_i = 0


# --- Simulation ------------------------------------------------------------

func _physics_process(delta: float) -> void:
	if not alive or battle.finished:
		return
	match order:
		Order.MOVE:
			if _follow_path(delta):
				order = Order.IDLE
		Order.ATTACK:
			_do_attack(delta)
		Order.ATTACK_MOVE:
			_engaged = _enemy_in_range() != null
			if not _engaged and _follow_path(delta):
				order = Order.IDLE
		Order.ATTACK_GROUND:
			var d := global_position.distance_to(order_point)
			var w := _indirect_weapon()
			if w and d > w.range * 0.95:
				_step_towards(order_point, delta)
	_update_weapons(delta)


func _do_attack(delta: float) -> void:
	if order_target == null or not order_target.alive:
		command_halt()
		return
	var can_hit := false
	for w in weapons:
		if _weapon_can_hit(w, order_target):
			can_hit = true
			break
	if can_hit:
		_face(order_target.global_position)
		return
	_repath_timer -= delta
	if path.is_empty() or _repath_timer <= 0.0:
		_repath_timer = 1.0
		_set_path(order_target.global_position)
	_follow_path(delta)


## Moves along the current path; returns true when the end is reached.
func _follow_path(delta: float) -> bool:
	if path_i >= path.size():
		return true
	var tgt := path[path_i]
	if _step_towards(tgt, delta):
		path_i += 1
	return path_i >= path.size()


func _step_towards(tgt: Vector3, delta: float) -> bool:
	var to := Vector3(tgt.x - global_position.x, 0, tgt.z - global_position.z)
	var dist := to.length()
	var step := type.speed * delta
	if dist <= step or dist < 0.05:
		global_position = Vector3(tgt.x, 0, tgt.z)
		return true
	global_position += to / dist * step
	_face(tgt)
	return false


func _face(p: Vector3) -> void:
	var to := Vector3(p.x - global_position.x, 0, p.z - global_position.z)
	if to.length_squared() < 0.01:
		return
	var target_yaw := atan2(-to.x, -to.z)
	body.rotation.y = lerp_angle(body.rotation.y, target_yaw, 0.2)


func is_moving() -> bool:
	match order:
		Order.MOVE:
			return true
		Order.ATTACK_MOVE:
			return not _engaged
		Order.ATTACK:
			return path_i < path.size()
	return false


func _indirect_weapon() -> WeaponDef:
	for w in weapons:
		if w.indirect:
			return w
	return null


func _weapon_can_hit(w: WeaponDef, target: BattleUnit) -> bool:
	var d := global_position.distance_to(target.global_position)
	if d > w.range or d < w.min_range:
		return false
	return w.indirect or battle.has_los(self, target)


func _enemy_in_range() -> BattleUnit:
	var best: BattleUnit = null
	var best_d := INF
	for e in battle.enemies_of(side):
		var d := global_position.distance_to(e.global_position)
		if d < best_d and d <= max_range():
			for w in weapons:
				if _weapon_can_hit(w, e):
					best = e
					best_d = d
					break
	return best


func _update_weapons(delta: float) -> void:
	var moving := is_moving()
	for i in weapons.size():
		cooldowns[i] -= delta
		if cooldowns[i] > 0.0:
			continue
		var w := weapons[i]
		# Heavy weapons (and everything but tank MGs) need to stop to fire.
		if moving and (w.indirect or type.id != "tank"):
			continue
		if order == Order.ATTACK_GROUND and w.indirect:
			var d := global_position.distance_to(order_point)
			if d <= w.range and d >= w.min_range:
				battle.fire_indirect(self, w, order_point)
				cooldowns[i] = w.cooldown
			continue
		var target: BattleUnit = null
		if order == Order.ATTACK and order_target and order_target.alive \
				and _weapon_can_hit(w, order_target):
			target = order_target
		else:
			target = _nearest_target_for(w)
		if target == null:
			continue
		if w.indirect:
			battle.fire_indirect(self, w, target.global_position)
		else:
			battle.fire_direct(self, w, target)
		cooldowns[i] = w.cooldown


func _nearest_target_for(w: WeaponDef) -> BattleUnit:
	var best: BattleUnit = null
	var best_d := INF
	for e in battle.enemies_of(side):
		var d := global_position.distance_squared_to(e.global_position)
		if d < best_d and _weapon_can_hit(w, e):
			best = e
			best_d = d
	return best


func take_damage(amount: float) -> void:
	if not alive:
		return
	health -= amount
	if health <= 0.0:
		health = 0.0
		alive = false
		battle.on_unit_died(self)
		_die()
		return
	# Hide squad members as the unit loses strength.
	var visible_n := ceili(health / max_health * members.size())
	for i in members.size():
		members[i].visible = i < visible_n


func _die() -> void:
	set_physics_process(false)
	selection_ring.visible = false
	var tw := create_tween()
	tw.tween_property(body, "scale", Vector3(1.0, 0.15, 1.0), 0.4)
	tw.tween_property(body, "position:y", -0.3, 1.5)
	# The wreck stays on the field (nothing else holds a dangling reference).
