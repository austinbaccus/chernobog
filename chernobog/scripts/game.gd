extends Node
## Autoload "Game": owns the running campaign, switches between the main
## menu, campaign map and battles, and holds display settings.

const MAIN_MENU := "res://scenes/main_menu.tscn"
const CAMPAIGN := "res://scenes/campaign.tscn"
const BATTLE := "res://scenes/battle.tscn"

var campaign: CampaignState
var settings := {"vsync": true, "max_fps": 0, "show_fps": true}

var _parked_scene: Node = null
var _battle_done: Callable

var _shot_path := ""
var _shot_frames := 0
var _shot_demo := ""


func _ready() -> void:
	process_mode = Node.PROCESS_MODE_ALWAYS
	apply_settings()
	_parse_cmdline()


func _exit_tree() -> void:
	if _parked_scene:
		_parked_scene.free()


func apply_settings() -> void:
	DisplayServer.window_set_vsync_mode(
		DisplayServer.VSYNC_ENABLED if settings.vsync else DisplayServer.VSYNC_DISABLED)
	Engine.max_fps = settings.max_fps


func _input(event: InputEvent) -> void:
	if event is InputEventKey and event.pressed and not event.echo:
		match event.keycode:
			KEY_F11:
				var full := DisplayServer.window_get_mode() == DisplayServer.WINDOW_MODE_FULLSCREEN
				DisplayServer.window_set_mode(
					DisplayServer.WINDOW_MODE_WINDOWED if full else DisplayServer.WINDOW_MODE_FULLSCREEN)
			KEY_F3:
				settings.show_fps = not settings.show_fps


# --- Flow ------------------------------------------------------------------

func new_campaign(num_cpus: int, seed: int) -> void:
	campaign = MapGenerator.generate(seed, num_cpus + 1)
	get_tree().change_scene_to_file(CAMPAIGN)


func to_main_menu() -> void:
	campaign = null
	if _parked_scene:
		_parked_scene.queue_free()
		_parked_scene = null
	get_tree().paused = false
	get_tree().change_scene_to_file.call_deferred(MAIN_MENU)


## Opens a battle on top of the current scene, which is parked (kept in
## memory, out of the tree) until the battle ends. on_done receives the
## battle result {winner_side, survivors}.
func start_battle(setup: Dictionary, on_done: Callable) -> void:
	var tree := get_tree()
	_parked_scene = tree.current_scene
	if _parked_scene:
		tree.root.remove_child(_parked_scene)
	_battle_done = on_done
	var battle: Node = load(BATTLE).instantiate()
	battle.configure(setup)
	battle.battle_finished.connect(_on_battle_finished.bind(battle))
	tree.root.add_child(battle)
	tree.current_scene = battle


func _on_battle_finished(result: Dictionary, battle: Node) -> void:
	var tree := get_tree()
	battle.queue_free()
	if _parked_scene:
		tree.root.add_child(_parked_scene)
		tree.current_scene = _parked_scene
		_parked_scene = null
	if _battle_done.is_valid():
		_battle_done.call(result)


## Builds a battle setup from two campaign armies.
func battle_setup_for(attacker: Army, defender: Army) -> Dictionary:
	var t := campaign.tile_at(defender.coord)
	return {
		"terrain": t.terrain,
		"has_city": t.has_city,
		"title": "Battle of %s" % (t.city_name if t.has_city else Terrain.name_of(t.terrain)),
		"seed": hash(defender.coord) + campaign.turn,
		"sides": [
			_side_for(attacker, true),
			_side_for(defender, false),
		],
	}


func _side_for(army: Army, attacking: bool) -> Dictionary:
	var p := campaign.players[army.owner]
	return {
		"name": p.name,
		"units": army.units.duplicate(),
		"human": not p.is_ai,
		"shade": p.shade,
		"attacker": attacking,
	}


func start_quick_battle() -> void:
	campaign = null
	var units_a: Array[UnitData] = []
	var units_b: Array[UnitData] = []
	var id := 1
	for t in ["infantry", "infantry", "infantry", "infantry", "tank", "tank", "artillery"]:
		units_a.append(UnitData.create(id, t))
		id += 1
		units_b.append(UnitData.create(id, t))
		id += 1
	var setup := {
		"terrain": Terrain.Type.GRASSLAND, "has_city": false, "title": "Quick battle",
		"seed": randi(),
		"sides": [
			{"name": "You", "units": units_a, "human": true, "shade": 0.97, "attacker": true},
			{"name": "CPU", "units": units_b, "human": false, "shade": 0.06, "attacker": false},
		],
	}
	start_battle(setup, func(_r: Dictionary) -> void: to_main_menu())


# --- Screenshot / demo harness ----------------------------------------------
# Usage: Godot --path chernobog -- --screenshot=/abs/out.png [--frames=60]
#        [--demo=campaign|campaign_select|battle|menu]

func _parse_cmdline() -> void:
	for arg in OS.get_cmdline_user_args():
		if arg.begins_with("--screenshot="):
			_shot_path = arg.get_slice("=", 1)
		elif arg.begins_with("--frames="):
			_shot_frames = int(arg.get_slice("=", 1))
		elif arg.begins_with("--demo="):
			_shot_demo = arg.get_slice("=", 1)
	if _shot_demo != "":
		_run_demo.call_deferred()
	if _shot_path != "":
		_take_screenshot.call_deferred()


func _run_demo() -> void:
	match _shot_demo:
		"campaign", "campaign_select":
			new_campaign(1, 12345)
		"battle", "battle_action":
			await get_tree().process_frame
			start_quick_battle()
			if _shot_demo == "battle_action":
				await get_tree().process_frame
				var b: Node = get_tree().current_scene
				b.set_selection(b.alive_units(b.human_side))
				var inf: Array = b.alive_units(b.human_side).filter(
						func(u: Node) -> bool: return u.type.can_build_fortifications)
				for i in 2:
					b.build_wall(b.human_side, inf[i].global_position + Vector3(0, 0, -5), 0.0)
				for u in b.alive_units(b.human_side):
					if not u.has_indirect():
						u.command_attack_move(u.global_position + Vector3(0, 0, -60))
				b.cam.distance = 90.0
				b.cam.focus(Vector3(0, 0, 10))
		"bench":
			await get_tree().process_frame
			_bench()


func _take_screenshot() -> void:
	var frames := _shot_frames if _shot_frames > 0 else 90
	for i in frames:
		await get_tree().process_frame
		if i == 10 and _shot_demo == "campaign_select":
			var scene := get_tree().current_scene
			if scene and scene.has_method("demo_select_first_army"):
				scene.demo_select_first_army()
	await RenderingServer.frame_post_draw
	var img := get_viewport().get_texture().get_image()
	img.save_png(_shot_path)
	print("Saved screenshot to ", _shot_path)
	get_tree().quit()


## Big forest battle with vsync off; prints the average FPS.
func _bench() -> void:
	settings.vsync = false
	settings.max_fps = 0
	apply_settings()
	var a: Array[UnitData] = []
	var b: Array[UnitData] = []
	var types := ["infantry", "infantry", "infantry", "tank", "artillery"]
	for i in 20:
		a.append(UnitData.create(i + 1, types[i % types.size()]))
		b.append(UnitData.create(i + 100, types[i % types.size()]))
	var setup := {"terrain": Terrain.Type.FOREST, "has_city": true, "title": "Benchmark", "seed": 9,
		"sides": [
			{"name": "A", "units": a, "human": false, "shade": 0.97, "attacker": true},
			{"name": "B", "units": b, "human": false, "shade": 0.06, "attacker": false}]}
	start_battle(setup, func(_r: Dictionary) -> void: pass)
	var battle: Node = get_tree().current_scene
	battle.cam.distance = 120.0
	battle.cam.focus(Vector3.ZERO)
	for i in 60:
		await get_tree().process_frame
	var t0 := Time.get_ticks_usec()
	var frames := 0
	var worst := 0.0
	var last := t0
	while Time.get_ticks_usec() - t0 < 15_000_000:
		await get_tree().process_frame
		var now := Time.get_ticks_usec()
		worst = maxf(worst, (now - last) / 1000.0)
		last = now
		frames += 1
	var secs := (Time.get_ticks_usec() - t0) / 1e6
	print("BENCH avg_fps=%.1f worst_frame_ms=%.1f units_alive=%d" % [
		frames / secs, worst, battle.units.filter(func(u: Node) -> bool: return u.alive).size()])
	get_tree().quit()