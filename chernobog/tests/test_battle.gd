extends TestCase

const BATTLE := "res://scenes/battle.tscn"


func _units(types: Array, start_id: int) -> Array[UnitData]:
	var out: Array[UnitData] = []
	for i in types.size():
		out.append(UnitData.create(start_id + i, types[i]))
	return out


func _setup(a: Array, b: Array, human_a := false, terrain := Terrain.Type.GRASSLAND) -> Dictionary:
	return {"terrain": terrain, "has_city": false, "title": "Test", "seed": 5, "no_obstacles": true,
		"sides": [
			{"name": "A", "units": _units(a, 100), "human": human_a, "shade": 0.97, "attacker": true},
			{"name": "B", "units": _units(b, 200), "human": false, "shade": 0.06, "attacker": false}]}


func _spawn(setup: Dictionary) -> Battle:
	# Headless windows are 0x0; use a fixed, unscaled viewport so screen
	# coordinates for simulated mouse input are meaningful.
	tree.root.content_scale_mode = Window.CONTENT_SCALE_MODE_DISABLED
	tree.root.size = Vector2i(1600, 900)
	var b: Battle = load(BATTLE).instantiate()
	b.configure(setup)
	tree.root.add_child(b)
	return b


func _run(b: Battle, seconds: float, until: Callable) -> void:
	var t := 0.0
	while t < seconds and not until.call():
		await tree.physics_frame
		t += b.get_physics_process_delta_time()  # Already scaled by time_scale.


func test_ai_battle_runs_to_completion() -> void:
	Engine.time_scale = 4.0
	var b := _spawn(_setup(["tank", "tank", "infantry", "infantry", "artillery"],
			["infantry", "infantry"]))
	var out := {}
	b.battle_finished.connect(func(r: Dictionary) -> void: out.merge(r))
	await _run(b, 300.0, func() -> bool: return not out.is_empty())
	Engine.time_scale = 1.0
	check(not out.is_empty(), "battle finished within 300 s")
	if not out.is_empty():
		check_eq(out.winner_side, 0, "stronger side wins")
		check(out.survivors.size() > 0, "winner has survivors")
		for id in out.survivors:
			check(id >= 100 and id < 200, "survivors are from the winning side")
	b.queue_free()
	await tree.process_frame


func test_select_and_move_with_mouse() -> void:
	var b := _spawn(_setup(["infantry"], ["infantry"], true))
	b.set_physics_process(false)  # Keep the enemy AI out of the way.
	for i in 3:
		await tree.process_frame
	var u := b.alive_units(0)[0]
	var sp: Vector2 = b.screen_pos(u)
	_click(sp, MOUSE_BUTTON_LEFT)
	check(b.selected.has(u), "left click selects the unit")
	var dest := u.global_position + Vector3(10, 0, -25)
	var dest_sp := b.cam.camera.unproject_position(dest)
	_click(dest_sp, MOUSE_BUTTON_RIGHT)
	check_eq(u.order, BattleUnit.Order.MOVE, "right click gives a move order")
	var start_d := u.global_position.distance_to(dest)
	Engine.time_scale = 4.0
	await _run(b, 12.0, func() -> bool: return u.order == BattleUnit.Order.IDLE)
	Engine.time_scale = 1.0
	check(u.global_position.distance_to(dest) < 3.0,
			"unit reached the destination (%.1f m left of %.1f)" % [u.global_position.distance_to(dest), start_d])
	# Drag-box selection, then Escape clears it.
	_drag(sp + Vector2(-400, -400), sp + Vector2(400, 400))
	check(b.selected.has(u), "box select")
	_key(KEY_ESCAPE)
	check(b.selected.is_empty(), "escape deselects")
	b.queue_free()
	await tree.process_frame


func test_fortifications_block_paths_and_give_cover() -> void:
	var setup := _setup(["infantry"], ["infantry"], true)
	setup.sides[1].attacker = true  # So the CPU doesn't dig in.
	var b := _spawn(setup)
	b.set_physics_process(false)
	await tree.physics_frame
	var me := b.alive_units(0)[0]
	var enemy := b.alive_units(1)[0]
	check(b.can_build_at(0, Vector3(0, 0, -60)) != "", "can't build far from infantry")
	var spot := me.global_position + Vector3(0, 0, -4)
	check(b.build_wall(0, spot, 0.0), "wall built")
	check_eq(b.walls_left[0], Battle.WALLS_PER_SIDE - 1, "wall used up")
	check(b.astar.is_point_solid(b.world_to_cell(spot)), "wall blocks pathing")
	await tree.physics_frame
	await tree.physics_frame
	check(b.in_cover(enemy, me), "unit behind the wall is in cover")
	check(b.walls_left[1] == Battle.WALLS_PER_SIDE, "attacking CPU built nothing")
	check(not b.in_cover(me, enemy), "enemy is not in cover")
	check(b.has_los(me, enemy), "low walls don't block line of sight")
	b.queue_free()
	await tree.process_frame


func test_obstacles_block_line_of_sight() -> void:
	var b := _spawn(_setup(["infantry"], ["infantry"], true))
	b.set_physics_process(false)
	await tree.physics_frame
	var me := b.alive_units(0)[0]
	var enemy := b.alive_units(1)[0]
	var mid := (me.global_position + enemy.global_position) * 0.5
	b._add_obstacle(Vector3(20, 8, 4), mid, 0.0, Node3D.new(), Battle.LAYER_OBSTACLE)
	await tree.physics_frame
	await tree.physics_frame
	check(not b.has_los(me, enemy), "rock blocks line of sight")
	b.queue_free()
	await tree.process_frame


func test_artillery_fires_at_ground() -> void:
	var b := _spawn(_setup(["artillery"], ["infantry"], true))
	b.set_physics_process(false)  # Enemy stays put.
	await tree.physics_frame
	var art := b.alive_units(0)[0]
	var enemy := b.alive_units(1)[0]
	art.command_attack_ground(enemy.global_position)
	check_eq(art.order, BattleUnit.Order.ATTACK_GROUND, "attack-ground order")
	Engine.time_scale = 4.0
	await _run(b, 60.0, func() -> bool: return enemy.health < enemy.max_health)
	Engine.time_scale = 1.0
	check(enemy.health < enemy.max_health, "shells damaged the target area")
	b.queue_free()
	await tree.process_frame


func test_units_have_multiple_weapons() -> void:
	var tank := UnitData.create(1, "tank")
	check_eq(tank.weapons().size(), 2, "tank has cannon + machine gun")
	var art := UnitData.create(2, "artillery")
	check(art.weapons()[0].indirect, "artillery is indirect fire")


func _click(pos: Vector2, button: MouseButton) -> void:
	for pressed in [true, false]:
		var ev := InputEventMouseButton.new()
		ev.button_index = button
		ev.pressed = pressed
		ev.position = pos
		ev.global_position = pos
		tree.root.push_input(ev)


func _drag(from: Vector2, to: Vector2) -> void:
	var ev := InputEventMouseButton.new()
	ev.button_index = MOUSE_BUTTON_LEFT
	ev.pressed = true
	ev.position = from
	tree.root.push_input(ev)
	var up := InputEventMouseButton.new()
	up.button_index = MOUSE_BUTTON_LEFT
	up.pressed = false
	up.position = to
	tree.root.push_input(up)


func _key(k: Key) -> void:
	var ev := InputEventKey.new()
	ev.keycode = k
	ev.pressed = true
	tree.root.push_input(ev)


func test_cpu_defender_digs_in() -> void:
	var b := _spawn(_setup(["infantry"], ["infantry", "infantry"]))
	b.set_physics_process(false)
	check_eq(b.walls_left[1], Battle.WALLS_PER_SIDE - 2, "CPU defender built two walls")
	check_eq(b.walls_left[0], Battle.WALLS_PER_SIDE, "attacker built none")
	b.queue_free()
	await tree.process_frame
