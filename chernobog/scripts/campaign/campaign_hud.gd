class_name CampaignHUD
extends CanvasLayer
## Campaign interface: top bar, tile/army panel, event log, dialogs.

var view: Node  # campaign_view.gd

var _status: Label
var _end_turn: Button
var _panel_box: VBoxContainer
var _log: Label
var _log_lines: Array[String] = []
var _flash: Label
var _flash_time := 0.0
var _dialog: PanelContainer
var _dialog_text: Label
var _game_over: PanelContainer
var _game_over_text: Label


func _ready() -> void:
	var root := Control.new()
	root.set_anchors_preset(Control.PRESET_FULL_RECT)
	root.mouse_filter = Control.MOUSE_FILTER_IGNORE
	add_child(root)

	# Top bar
	var top := PanelContainer.new()
	top.add_theme_stylebox_override("panel", Gfx.panel_style())
	top.set_anchors_preset(Control.PRESET_TOP_WIDE)
	top.offset_bottom = 40
	root.add_child(top)
	var top_row := HBoxContainer.new()
	top.add_child(top_row)
	_status = Label.new()
	_status.size_flags_horizontal = Control.SIZE_EXPAND_FILL
	_status.vertical_alignment = VERTICAL_ALIGNMENT_CENTER
	top_row.add_child(_status)
	var menu := Button.new()
	menu.text = "Main menu"
	menu.focus_mode = Control.FOCUS_NONE
	menu.pressed.connect(func() -> void: get_node("/root/Game").to_main_menu())
	top_row.add_child(menu)
	_end_turn = Button.new()
	_end_turn.name = "EndTurn"
	_end_turn.text = "End turn (Space)"
	_end_turn.focus_mode = Control.FOCUS_NONE
	_end_turn.custom_minimum_size = Vector2(150, 0)
	_end_turn.pressed.connect(func() -> void: view.end_turn())
	top_row.add_child(_end_turn)

	# Right-hand info panel
	var side := PanelContainer.new()
	side.add_theme_stylebox_override("panel", Gfx.panel_style())
	side.set_anchors_preset(Control.PRESET_RIGHT_WIDE)
	side.offset_left = -300
	side.offset_top = 48
	side.offset_bottom = -8
	side.offset_right = -8
	root.add_child(side)
	var scroll := ScrollContainer.new()
	scroll.horizontal_scroll_mode = ScrollContainer.SCROLL_MODE_DISABLED
	side.add_child(scroll)
	_panel_box = VBoxContainer.new()
	_panel_box.size_flags_horizontal = Control.SIZE_EXPAND_FILL
	_panel_box.add_theme_constant_override("separation", 6)
	scroll.add_child(_panel_box)

	# Event log
	_log = Label.new()
	_log.set_anchors_preset(Control.PRESET_BOTTOM_LEFT)
	_log.offset_left = 10
	_log.offset_top = -150
	_log.offset_right = 560
	_log.offset_bottom = -34
	_log.vertical_alignment = VERTICAL_ALIGNMENT_BOTTOM
	_log.autowrap_mode = TextServer.AUTOWRAP_WORD_SMART
	_style_overlay(_log)
	root.add_child(_log)

	var help := Label.new()
	help.text = "LMB select · RMB move / attack · WASD pan · wheel zoom · Space end turn · Esc deselect"
	help.set_anchors_preset(Control.PRESET_BOTTOM_LEFT)
	help.offset_left = 10
	help.offset_top = -28
	help.offset_right = 900
	help.offset_bottom = -6
	_style_overlay(help)
	root.add_child(help)

	_flash = Label.new()
	_flash.set_anchors_preset(Control.PRESET_CENTER_TOP)
	_flash.offset_top = 52
	_flash.offset_left = -300
	_flash.offset_right = 300
	_flash.horizontal_alignment = HORIZONTAL_ALIGNMENT_CENTER
	_style_overlay(_flash)
	root.add_child(_flash)

	var fps := FPSLabel.new()
	root.add_child(fps)
	fps.position = Vector2(fps.position.x, 48)

	_dialog = _make_dialog(root)
	_dialog_text = _dialog.get_child(0).get_child(0)
	var row := HBoxContainer.new()
	row.alignment = BoxContainer.ALIGNMENT_CENTER
	_dialog.get_child(0).add_child(row)
	var fight := Button.new()
	fight.name = "Fight"
	fight.text = "Fight battle"
	fight.pressed.connect(func() -> void: view.fight_pending_battle())
	row.add_child(fight)
	var auto := Button.new()
	auto.name = "AutoResolve"
	auto.text = "Auto-resolve"
	auto.pressed.connect(func() -> void: view.auto_resolve_pending_battle())
	row.add_child(auto)

	_game_over = _make_dialog(root)
	_game_over_text = _game_over.get_child(0).get_child(0)
	var back := Button.new()
	back.text = "Main menu"
	back.pressed.connect(func() -> void: get_node("/root/Game").to_main_menu())
	_game_over.get_child(0).add_child(back)


func _make_dialog(root: Control) -> PanelContainer:
	var d := PanelContainer.new()
	d.add_theme_stylebox_override("panel", Gfx.panel_style())
	d.set_anchors_preset(Control.PRESET_CENTER)
	d.custom_minimum_size = Vector2(420, 0)
	d.offset_left = -210
	d.offset_right = 210
	d.offset_top = -70
	d.offset_bottom = 70
	var box := VBoxContainer.new()
	box.add_theme_constant_override("separation", 14)
	d.add_child(box)
	var text := Label.new()
	text.autowrap_mode = TextServer.AUTOWRAP_WORD_SMART
	text.horizontal_alignment = HORIZONTAL_ALIGNMENT_CENTER
	box.add_child(text)
	d.visible = false
	root.add_child(d)
	return d


func _style_overlay(l: Label) -> void:
	l.mouse_filter = Control.MOUSE_FILTER_IGNORE
	l.add_theme_color_override("font_color", Color(0.95, 0.95, 0.95))
	l.add_theme_color_override("font_outline_color", Color(0, 0, 0))
	l.add_theme_constant_override("outline_size", 5)


func _process(delta: float) -> void:
	if _flash_time > 0.0:
		_flash_time -= delta
		_flash.visible = _flash_time > 0.0


func flash(msg: String) -> void:
	_flash.text = msg
	_flash_time = 2.5
	_flash.visible = true


func add_log(msg: String) -> void:
	_log_lines.append(msg)
	if _log_lines.size() > 6:
		_log_lines.pop_front()
	if _log:
		_log.text = "\n".join(_log_lines)


func show_battle_prompt(text: String) -> void:
	_dialog_text.text = text
	_dialog.visible = true


func hide_battle_prompt() -> void:
	_dialog.visible = false


func show_game_over(won: bool) -> void:
	_game_over_text.text = "Victory! You have conquered the map." if won \
			else "Defeat. Your nation has fallen."
	_game_over.visible = true


func refresh() -> void:
	if _status == null:
		return
	var s: CampaignState = view.state
	var cp := s.players[s.current_player]
	var human := s.human_player()
	var hp := s.players[human] if human >= 0 else cp
	_status.text = "  Turn %d   ·   %s   ·   Wealth %d (+%d/turn)   ·   Cities %d" % [
		s.turn, "Your turn" if s.is_human(s.current_player) else cp.name + " is moving",
		hp.wealth, s.income_of(hp.index), s.cities_of(hp.index).size()]
	_end_turn.disabled = not view.is_human_turn()
	for c in _panel_box.get_children():
		_panel_box.remove_child(c)
		c.queue_free()
	var coord: Vector2i = view.selected_tile
	var t := s.tile_at(coord)
	if t == null:
		_add_text("Select a tile or army.", true)
		_add_players(s)
		return
	var title := t.city_name if t.has_city else Terrain.name_of(t.terrain)
	_add_text(title, true)
	var info: Array[String] = []
	info.append("Terrain: %s (move cost %s)" % [Terrain.name_of(t.terrain),
			"—" if not t.is_passable() else str(Terrain.move_cost(t.terrain))])
	info.append("Owner: %s" % (s.players[t.owner].name if t.owner >= 0 else "Unclaimed"))
	var imps: Array[String] = []
	if t.has_city:
		imps.append("City")
	if t.has_road:
		imps.append("Road")
	if t.has_factory:
		imps.append("Factory")
	if t.has_bank:
		imps.append("Bank")
	info.append("Improvements: %s" % (", ".join(imps) if not imps.is_empty() else "none"))
	if t.has_city:
		info.append("Income: %d" % (CampaignState.CITY_INCOME + (CampaignState.BANK_INCOME if t.has_bank else 0)))
	_add_text("\n".join(info))

	var mine: bool = t.owner == s.current_player and view.is_human_turn()
	if mine:
		_add_text("Build", true)
		if t.is_passable() and not t.has_road:
			_add_button("Road (%d)" % s.build_cost("road"), "BuildRoad", s.can_build(coord, "road"),
					func() -> void: view.build("road"))
		if t.has_city and not t.has_factory:
			_add_button("Factory (%d)" % s.build_cost("factory"), "BuildFactory",
					s.can_build(coord, "factory"), func() -> void: view.build("factory"))
		if t.has_city and not t.has_bank:
			_add_button("Bank (%d)" % s.build_cost("bank"), "BuildBank", s.can_build(coord, "bank"),
					func() -> void: view.build("bank"))
		if t.has_city and t.has_factory:
			_add_text("Recruit", true)
			for id in Catalog.unit_type_ids():
				var ut := Catalog.unit_type(id)
				_add_button("%s (%d)" % [ut.display_name, ut.cost], "Recruit_" + id,
						s.can_recruit(coord, id), func() -> void: view.recruit(id))

	var army := s.army_at(coord)
	if army:
		_add_text("Army", true)
		var lines: Array[String] = []
		lines.append("Owner: %s" % s.players[army.owner].name)
		lines.append("%d / %d units" % [army.units.size(), CampaignState.MAX_ARMY_UNITS])
		lines.append(army.describe())
		if army.owner == s.current_player:
			lines.append("Moves: %.1f / %.1f" % [army.moves_left, army.max_moves()])
		_add_text("\n".join(lines))
		if s.is_human(army.owner):
			_add_text("Right-click a highlighted tile to move. Dark tiles are attacks.")
	_add_players(s)


func _add_players(s: CampaignState) -> void:
	_add_text("Nations", true)
	var lines: Array[String] = []
	for p in s.players:
		var shade := "white" if p.shade > 0.9 else ("black" if p.shade < 0.1 else "gray")
		lines.append("%s (%s): %s" % [p.name, shade,
				"eliminated" if p.eliminated else "%d cities, %d armies" % [
					s.cities_of(p.index).size(), s.armies_of(p.index).size()]])
	_add_text("\n".join(lines))


func _add_text(t: String, header := false) -> void:
	var l := Label.new()
	l.text = t
	l.autowrap_mode = TextServer.AUTOWRAP_WORD_SMART
	l.custom_minimum_size = Vector2(270, 0)
	if header:
		l.add_theme_font_size_override("font_size", 18)
	_panel_box.add_child(l)


func _add_button(text: String, node_name: String, why_not: String, cb: Callable) -> void:
	var b := Button.new()
	b.text = text
	b.name = node_name
	b.focus_mode = Control.FOCUS_NONE
	b.disabled = why_not != ""
	b.tooltip_text = why_not
	b.pressed.connect(cb)
	_panel_box.add_child(b)
