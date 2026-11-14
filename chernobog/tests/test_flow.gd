extends TestCase
## End-to-end checks of the campaign scene, its HUD and the battle hand-off.

var game: Node


func _open_campaign(seed := 12345) -> Node:
	tree.root.content_scale_mode = Window.CONTENT_SCALE_MODE_DISABLED
	tree.root.size = Vector2i(1600, 900)
	game = tree.root.get_node("Game")
	game.campaign = MapGenerator.generate(seed, 2)
	var view: Node = load("res://scenes/campaign.tscn").instantiate()
	tree.root.add_child(view)
	tree.current_scene = view
	await tree.process_frame
	return view


func _close(view: Node) -> void:
	view.queue_free()
	tree.current_scene = null
	game.campaign = null
	await tree.process_frame


func _press(view: Node, button_name: String) -> bool:
	var b: Button = view.hud.find_child(button_name, true, false)
	if b == null or b.disabled:
		return false
	b.pressed.emit()
	return true


func _right_click_tile(view: Node, c: Vector2i) -> void:
	var p: Vector3 = Hex.to_world(c, view.HEX_SIZE) + Vector3(0, 0.2, 0)
	var sp: Vector2 = view.cam.camera.unproject_position(p)
	for pressed in [true, false]:
		var ev := InputEventMouseButton.new()
		ev.button_index = MOUSE_BUTTON_RIGHT
		ev.pressed = pressed
		ev.position = sp
		tree.root.push_input(ev)


func test_move_build_recruit_end_turn() -> void:
	var view := await _open_campaign()
	var s: CampaignState = view.state
	var army: Army = s.armies_of(0)[0]
	var capital := army.coord
	view.select_tile(capital)
	check_eq(view.selected_army_id, army.id, "clicking the capital selects our army")
	# Find a reachable plain move tile two steps away and right-click it.
	var dest := Vector2i.MAX
	for c in view._reach:
		if view._reach[c].kind == "move" and Hex.distance(c, capital) == 2:
			dest = c
			break
	check(dest != Vector2i.MAX, "has a reachable tile")
	_right_click_tile(view, dest)
	check_eq(army.coord, dest, "right-click moved the army")
	check(army.moves_left < army.max_moves(), "movement spent")
	# Build a bank and recruit in the capital through the HUD buttons.
	view.select_tile(capital)
	check(_press(view, "BuildBank"), "bank button available")
	check(s.tile_at(capital).has_bank, "bank built")
	view.select_tile(capital)
	check(_press(view, "Recruit_infantry"), "recruit button available")
	var garrison := s.army_at(capital)
	check(garrison != null and garrison.units.size() == 1, "new army in capital")
	var wealth_before := s.players[0].wealth
	check(_press(view, "EndTurn"), "end turn button available")
	check_eq(s.current_player, 0, "CPU played and it's our turn again")
	check_eq(s.turn, 2, "turn 2")
	check_eq(s.players[0].wealth, wealth_before + s.income_of(0), "income received")
	await _close(view)


func test_attack_fight_and_withdraw() -> void:
	var view := await _open_campaign()
	var s: CampaignState = view.state
	var army: Army = s.armies_of(0)[0]
	# Drop a CPU army next to ours.
	var spot := Vector2i.MAX
	for n in Hex.neighbors(army.coord):
		var t := s.tile_at(n)
		if t and t.is_passable() and s.army_at(n) == null:
			spot = n
			break
	var enemy := s.create_army(1, spot, ["infantry"])
	view.select_tile(army.coord)
	view.order_move(spot)
	check(not view._pending_battle.is_empty(), "battle pending")
	check(_press(view, "Fight"), "fight button")
	await tree.process_frame
	var battle := tree.current_scene
	check(battle is Battle, "battle scene opened")
	check(view.get_parent() == null, "campaign parked during battle")
	if battle is Battle:
		check_eq(battle.alive_units(0).size(), army.units.size(), "our units in battle")
		check_eq(battle.alive_units(1).size(), 1, "enemy units in battle")
		battle.retreat()
		await tree.process_frame
	check(tree.current_scene == view, "back on the campaign map")
	check(not s.armies.has(army.id), "withdrawn army is lost")
	check(s.armies.has(enemy.id), "enemy survives")
	await _close(view)


func test_cpu_attack_prompt_and_auto_resolve() -> void:
	var view := await _open_campaign()
	var s: CampaignState = view.state
	var army: Army = s.armies_of(0)[0]
	var spot := Vector2i.MAX
	for n in Hex.neighbors(army.coord):
		var t := s.tile_at(n)
		if t and t.is_passable() and s.army_at(n) == null:
			spot = n
			break
	s.create_army(1, spot, ["tank", "tank", "tank", "tank", "tank", "tank"])
	_press(view, "EndTurn")
	check(not view._pending_battle.is_empty(), "CPU attack asks us to fight")
	check(not view.is_human_turn(), "input locked during prompt")
	check(_press(view, "AutoResolve"), "auto-resolve button")
	# The CPU may attack again (e.g. the city), so keep resolving.
	for i in 5:
		if view._pending_battle.is_empty():
			break
		_press(view, "AutoResolve")
	check(view._pending_battle.is_empty(), "battles resolved")
	check(s.current_player == 0 or s.winner() >= 0, "CPU finished its turn (or won)")
	await _close(view)
