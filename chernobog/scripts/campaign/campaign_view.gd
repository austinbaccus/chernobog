extends Node3D
## Campaign map scene: draws the hex map from Game.campaign and handles the
## human player's input. CPU turns run when the human ends their turn.

const HEX_SIZE := 1.0

var state: CampaignState
var cam: RTSCamera
var hud: CampaignHUD

var _static_root: Node3D
var _dynamic_root: Node3D
var _overlay_root: Node3D
var _path_root: Node3D

var selected_tile := Vector2i.MAX
var selected_army_id := -1
var _reach := {}
var _hover := Vector2i.MAX
## Battle waiting for the human to pick Fight / Auto-resolve.
var _pending_battle := {}
var _ai_running := false


func _ready() -> void:
	var game := get_node_or_null("/root/Game")
	if game and game.campaign == null:
		game.campaign = MapGenerator.generate(randi(), 2)
	state = game.campaign if game else MapGenerator.generate(1, 2)
	Gfx.make_environment(self, 0.2)
	cam = RTSCamera.new()
	cam.allow_rotate = false
	cam.distance = 18.0
	cam.min_distance = 5.0
	cam.max_distance = 45.0
	cam.pitch_deg = 58.0
	var max_x := Hex.to_world(Hex.offset_to_axial(state.width - 1, state.height - 1), HEX_SIZE)
	cam.bounds = Rect2(-2, -2, max_x.x + 4, max_x.z + 4)
	add_child(cam)
	_static_root = _child("Tiles")
	_dynamic_root = _child("Dynamic")
	_overlay_root = _child("Overlay")
	_path_root = _child("Path")
	_build_static()
	hud = CampaignHUD.new()
	hud.view = self
	add_child(hud)
	state.event_logged.connect(hud.add_log)
	for e in state.events.slice(-6):
		hud.add_log(e)
	var caps := state.cities_of(state.human_player())
	if not caps.is_empty():
		cam.focus(_world(caps[0].coord))
		select_tile(caps[0].coord)
	refresh()


func _child(n: String) -> Node3D:
	var node := Node3D.new()
	node.name = n
	add_child(node)
	return node


func _world(c: Vector2i) -> Vector3:
	return Hex.to_world(c, HEX_SIZE)


func _top(c: Vector2i) -> float:
	var t := state.tile_at(c)
	return Terrain.HEIGHT.get(t.terrain, 0.2) if t else 0.0


# --- Drawing ---------------------------------------------------------------

func _build_static() -> void:
	var meshes := {}
	for t: Tile in state.tiles.values():
		if not meshes.has(t.terrain):
			var cm := CylinderMesh.new()
			cm.radial_segments = 6
			cm.rings = 1
			cm.top_radius = HEX_SIZE * 0.97
			cm.bottom_radius = HEX_SIZE * 0.97
			cm.height = Terrain.HEIGHT[t.terrain]
			meshes[t.terrain] = cm
		var mi := MeshInstance3D.new()
		mi.mesh = meshes[t.terrain]
		mi.material_override = Gfx.mat(Terrain.SHADE[t.terrain])
		var p := _world(t.coord)
		mi.position = p + Vector3(0, Terrain.HEIGHT[t.terrain] * 0.5, 0)
		_static_root.add_child(mi)
		var top := Terrain.HEIGHT[t.terrain] as float
		var rng := RandomNumberGenerator.new()
		rng.seed = hash(t.coord)
		match t.terrain:
			Terrain.Type.FOREST:
				for i in 4:
					var off := Vector3(rng.randf_range(-0.45, 0.45), 0, rng.randf_range(-0.45, 0.45))
					var h := rng.randf_range(0.35, 0.5)
					_static_root.add_child(Gfx.cylinder(0.0, 0.16, h, 0.4, 6,
							p + off + Vector3(0, top + h * 0.5, 0)))
			Terrain.Type.MOUNTAIN:
				var mh := rng.randf_range(0.5, 0.75)
				_static_root.add_child(Gfx.cylinder(0.0, 0.6, mh, 0.9, 5,
						p + Vector3(rng.randf_range(-0.1, 0.1), top + mh * 0.5, 0)))


func refresh() -> void:
	for n in _dynamic_root.get_children():
		_dynamic_root.remove_child(n)
		n.queue_free()
	var ring_mesh := Gfx.hex_ring_mesh(HEX_SIZE * 0.80, HEX_SIZE * 0.94)
	for t: Tile in state.tiles.values():
		var p := _world(t.coord)
		var top := _top(t.coord)
		if t.owner >= 0:
			var ring := MeshInstance3D.new()
			ring.mesh = ring_mesh
			ring.material_override = Gfx.mat(state.players[t.owner].shade, true)
			ring.position = p + Vector3(0, top + 0.01, 0)
			_dynamic_root.add_child(ring)
		if t.has_road:
			_draw_road(t, p, top)
		if t.has_city:
			_draw_city(t, p, top)
	for a: Army in state.armies.values():
		_draw_army(a)
	_refresh_overlay()
	hud.refresh()


func _draw_road(t: Tile, p: Vector3, top: float) -> void:
	var dot := Gfx.cylinder(0.12, 0.12, 0.02, 0.25, 6, p + Vector3(0, top + 0.02, 0))
	_dynamic_root.add_child(dot)
	for n in Hex.neighbors(t.coord):
		var nt := state.tile_at(n)
		if nt == null or not nt.has_road:
			continue
		var q := _world(n)
		var mid := (p + q) * 0.5
		var seg := Gfx.box(Vector3(0.1, 0.02, HEX_SIZE * 0.866), 0.25)
		seg.position = (p + mid) * 0.5 + Vector3(0, top + 0.02, 0)
		seg.look_at_from_position(seg.position, Vector3(mid.x, seg.position.y, mid.z), Vector3.UP)
		_dynamic_root.add_child(seg)


func _draw_city(t: Tile, p: Vector3, top: float) -> void:
	var y := top
	_dynamic_root.add_child(Gfx.box(Vector3(0.26, 0.3, 0.24), 0.97, p + Vector3(-0.24, y + 0.15, -0.36)))
	_dynamic_root.add_child(Gfx.box(Vector3(0.22, 0.46, 0.22), 0.93, p + Vector3(0.02, y + 0.23, -0.42)))
	_dynamic_root.add_child(Gfx.box(Vector3(0.28, 0.22, 0.22), 0.97, p + Vector3(0.28, y + 0.11, -0.3)))
	if t.has_factory:
		_dynamic_root.add_child(Gfx.box(Vector3(0.3, 0.18, 0.24), 0.5, p + Vector3(-0.46, y + 0.09, 0.04)))
		_dynamic_root.add_child(Gfx.cylinder(0.04, 0.05, 0.4, 0.45, 8, p + Vector3(-0.38, y + 0.2, 0.1)))
	if t.has_bank:
		_dynamic_root.add_child(Gfx.box(Vector3(0.3, 0.06, 0.2), 0.98, p + Vector3(0.46, y + 0.2, 0.04)))
		for i in 3:
			_dynamic_root.add_child(Gfx.cylinder(0.025, 0.025, 0.17, 0.98, 6,
					p + Vector3(0.36 + i * 0.1, y + 0.085, 0.04)))
	var label := Label3D.new()
	var tags := ""
	if t.has_factory:
		tags += " [F]"
	if t.has_bank:
		tags += " [B]"
	label.text = t.city_name + tags
	label.billboard = BaseMaterial3D.BILLBOARD_ENABLED
	label.font_size = 48
	label.pixel_size = 0.0075
	label.outline_size = 12
	label.modulate = Color(0.05, 0.05, 0.05)
	label.outline_modulate = Color(1, 1, 1)
	label.position = p + Vector3(0, y + 0.8, -0.4)
	label.no_depth_test = true
	_dynamic_root.add_child(label)


func _draw_army(a: Army) -> void:
	var p := _world(a.coord) + Vector3(0.0, _top(a.coord), 0.42)
	var shade := state.players[a.owner].shade
	var contrast := 0.0 if shade > 0.5 else 1.0
	var root := Node3D.new()
	root.position = p
	_dynamic_root.add_child(root)
	var selected := a.id == selected_army_id
	root.add_child(Gfx.cylinder(0.34, 0.34, 0.06, contrast, 16, Vector3(0, 0.03, 0)))
	root.add_child(Gfx.cylinder(0.3, 0.3, 0.07, shade, 16, Vector3(0, 0.04, 0)))
	var n := mini(a.units.size(), 5)
	for i in n:
		var off := Vector3((i % 3 - 1) * 0.16, 0.12 + (i / 3) * 0.14, 0)
		root.add_child(Gfx.box(Vector3(0.12, 0.12, 0.12), shade, off))
	if selected:
		var ring := MeshInstance3D.new()
		var tm := TorusMesh.new()
		tm.inner_radius = 0.38
		tm.outer_radius = 0.44
		ring.mesh = tm
		ring.material_override = Gfx.mat(1.0, true)
		ring.position = Vector3(0, 0.05, 0)
		root.add_child(ring)
	var label := Label3D.new()
	label.text = str(a.units.size())
	label.billboard = BaseMaterial3D.BILLBOARD_ENABLED
	label.font_size = 56
	label.pixel_size = 0.007
	label.outline_size = 14
	label.modulate = Color(shade, shade, shade)
	label.outline_modulate = Color(contrast, contrast, contrast)
	label.position = Vector3(0, 0.55, 0)
	label.no_depth_test = true
	root.add_child(label)


func _refresh_overlay() -> void:
	for n in _overlay_root.get_children():
		_overlay_root.remove_child(n)
		n.queue_free()
	_reach = {}
	var army := state.get_army(selected_army_id)
	if army and army.owner == state.current_player and is_human_turn():
		_reach = state.reachable(army)
		var move_mesh := Gfx.hex_ring_mesh(HEX_SIZE * 0.5, HEX_SIZE * 0.62)
		var attack_mesh := Gfx.hex_fill_mesh(HEX_SIZE * 0.62)
		for c in _reach:
			var kind: String = _reach[c].kind
			if kind == "start":
				continue
			var mi := MeshInstance3D.new()
			mi.mesh = attack_mesh if kind == "attack" else move_mesh
			mi.material_override = Gfx.mat(0.1, true, 0.75 if kind == "attack" else 0.55)
			mi.position = _world(c) + Vector3(0, _top(c) + 0.015, 0)
			_overlay_root.add_child(mi)
	if selected_tile != Vector2i.MAX:
		var sel := MeshInstance3D.new()
		sel.mesh = Gfx.hex_ring_mesh(HEX_SIZE * 0.9, HEX_SIZE * 1.0)
		sel.material_override = Gfx.mat(1.0, true)
		sel.position = _world(selected_tile) + Vector3(0, _top(selected_tile) + 0.03, 0)
		_overlay_root.add_child(sel)
	_refresh_path()


func _refresh_path() -> void:
	for n in _path_root.get_children():
		_path_root.remove_child(n)
		n.queue_free()
	var army := state.get_army(selected_army_id)
	if army == null or _hover == Vector2i.MAX or not _reach.has(_hover):
		return
	var path := state.path_to(army, _hover, _reach)
	for c in path:
		var dot := Gfx.cylinder(0.09, 0.09, 0.04, 0.05, 10, _world(c) + Vector3(0, _top(c) + 0.05, 0))
		dot.material_override = Gfx.mat(0.05, true)
		_path_root.add_child(dot)


# --- Input -----------------------------------------------------------------

func is_human_turn() -> bool:
	return state.is_human(state.current_player) and not _ai_running \
			and _pending_battle.is_empty() and state.winner() < 0


func _pick(screen: Vector2) -> Vector2i:
	var gp: Variant = cam.ground_point(screen, 0.2)
	if gp == null:
		return Vector2i.MAX
	var c := Hex.from_world(gp, HEX_SIZE)
	return c if state.tiles.has(c) else Vector2i.MAX


func _unhandled_input(event: InputEvent) -> void:
	if event is InputEventMouseButton and event.pressed:
		var c := _pick(event.position)
		if event.button_index == MOUSE_BUTTON_LEFT:
			select_tile(c)
		elif event.button_index == MOUSE_BUTTON_RIGHT and c != Vector2i.MAX:
			order_move(c)
	elif event is InputEventMouseMotion:
		var c := _pick(event.position)
		if c != _hover:
			_hover = c
			_refresh_path()
	elif event is InputEventKey and event.pressed and not event.echo:
		match event.keycode:
			KEY_SPACE, KEY_ENTER:
				end_turn()
			KEY_ESCAPE:
				select_tile(Vector2i.MAX)


func select_tile(c: Vector2i) -> void:
	selected_tile = c
	selected_army_id = -1
	if c != Vector2i.MAX:
		var a := state.army_at(c)
		if a and state.is_human(a.owner):
			selected_army_id = a.id
	refresh()


func order_move(c: Vector2i) -> void:
	if not is_human_turn() or selected_army_id < 0:
		return
	var res := state.move_army(selected_army_id, c)
	if not res.ok:
		hud.flash(res.reason)
		return
	if res.has("merged_into"):
		selected_army_id = res.merged_into
	var army := state.get_army(selected_army_id)
	if army:
		selected_tile = army.coord
	refresh()
	if res.has("battle"):
		_ask_battle(res.battle)


func demo_select_first_army() -> void:
	var armies := state.armies_of(state.human_player())
	if not armies.is_empty():
		select_tile(armies[0].coord)
		var target := armies[0].coord + Vector2i(2, 0)
		_hover = target
		_refresh_path()


# --- Actions from the HUD --------------------------------------------------

func build(kind: String) -> void:
	if not is_human_turn():
		return
	if state.build(selected_tile, kind):
		refresh()
	else:
		hud.flash(state.can_build(selected_tile, kind))


func recruit(type_id: String) -> void:
	if not is_human_turn():
		return
	if state.recruit(selected_tile, type_id) == null:
		hud.flash(state.can_recruit(selected_tile, type_id))
		return
	select_tile(selected_tile)


func end_turn() -> void:
	if not is_human_turn():
		return
	state.end_turn()
	_run_ai()


## Runs CPU turns until it's the human's turn again, pausing for battles
## against the human.
func _run_ai() -> void:
	_ai_running = true
	var human := state.human_player()
	while state.winner() < 0 and not state.is_human(state.current_player) \
			and not (human >= 0 and state.players[human].eliminated):
		var res := CampaignAI.take_turn(state, state.current_player)
		if res.has("battle"):
			_ai_running = false
			refresh()
			_ask_battle(res.battle)
			return
		state.end_turn()
	_ai_running = false
	if selected_tile != Vector2i.MAX:
		select_tile(selected_tile)
	refresh()
	_check_game_over()


func _ask_battle(b: Dictionary) -> void:
	_pending_battle = b
	var a := state.get_army(b.attacker)
	var d := state.get_army(b.defender)
	var human_attacks := state.is_human(a.owner)
	var text := ""
	if human_attacks:
		text = "Your army (%d units) attacks %s's army (%d units)." % [
			a.units.size(), state.players[d.owner].name, d.units.size()]
	else:
		text = "%s attacks your army with %d units! You have %d." % [
			state.players[a.owner].name, a.units.size(), d.units.size()]
	hud.show_battle_prompt(text)
	refresh()


func fight_pending_battle() -> void:
	var b := _pending_battle
	var game := get_node("/root/Game")
	var setup: Dictionary = game.battle_setup_for(state.get_army(b.attacker), state.get_army(b.defender))
	game.start_battle(setup, func(result: Dictionary) -> void:
		_finish_battle(result.winner_side == 0, result.survivors))


func auto_resolve_pending_battle() -> void:
	var r := state.auto_resolve(_pending_battle.attacker, _pending_battle.defender)
	_finish_battle(r.attacker_won, r.survivors)


func _finish_battle(attacker_won: bool, survivors: Array) -> void:
	var b := _pending_battle
	_pending_battle = {}
	hud.hide_battle_prompt()
	state.resolve_battle(b.attacker, b.defender, attacker_won, survivors)
	if state.get_army(b.attacker) and state.is_human(state.get_army(b.attacker).owner) and attacker_won:
		selected_tile = b.coord
		selected_army_id = b.attacker
	if not state.is_human(state.current_player):
		_run_ai()  # The CPU was mid-turn.
		return
	refresh()
	_check_game_over()


func _check_game_over() -> void:
	var w := state.winner()
	var human := state.human_player()
	if w >= 0:
		hud.show_game_over(w == human)
	elif human >= 0 and state.players[human].eliminated:
		hud.show_game_over(false)
