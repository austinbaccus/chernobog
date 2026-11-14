class_name BattleHUD
extends CanvasLayer
## Battle interface: health bars, drag box, selection panel, orders,
## result screen.

var battle: Battle

var _overlay: Control
var _top: Label
var _info: Label
var _mode: Label
var _flash: Label
var _flash_time := 0.0
var _result: PanelContainer
var _result_text: Label
var _buttons := {}


func _ready() -> void:
	_overlay = Control.new()
	_overlay.set_anchors_preset(Control.PRESET_FULL_RECT)
	_overlay.mouse_filter = Control.MOUSE_FILTER_IGNORE
	_overlay.draw.connect(_draw_overlay)
	add_child(_overlay)

	var top := PanelContainer.new()
	top.add_theme_stylebox_override("panel", Gfx.panel_style())
	top.set_anchors_preset(Control.PRESET_TOP_WIDE)
	top.offset_bottom = 36
	add_child(top)
	var row := HBoxContainer.new()
	top.add_child(row)
	_top = Label.new()
	_top.size_flags_horizontal = Control.SIZE_EXPAND_FILL
	row.add_child(_top)
	var retreat := Button.new()
	retreat.text = "Withdraw (army is lost)"
	retreat.focus_mode = Control.FOCUS_NONE
	retreat.pressed.connect(func() -> void: battle.retreat())
	row.add_child(retreat)

	var bottom := PanelContainer.new()
	bottom.add_theme_stylebox_override("panel", Gfx.panel_style())
	bottom.set_anchors_preset(Control.PRESET_BOTTOM_WIDE)
	bottom.offset_top = -92
	add_child(bottom)
	var col := VBoxContainer.new()
	bottom.add_child(col)
	_info = Label.new()
	_info.text = ""
	col.add_child(_info)
	var brow := HBoxContainer.new()
	col.add_child(brow)
	_add_button(brow, "Halt (H)", "halt", func() -> void:
		for u in battle.selected:
			u.command_halt())
	_add_button(brow, "Attack-move (F)", "attack_move", func() -> void:
		if not battle.selected.is_empty():
			battle.mode = "attack_move")
	_add_button(brow, "Fire at ground (G)", "attack_ground", func() -> void:
		battle.mode = "attack_ground")
	_add_button(brow, "Build wall (B)", "build", func() -> void:
		battle.mode = "build")
	var help := Label.new()
	help.text = "   LMB select / drag box · RMB move or attack · WASD pan · Q/E or MMB rotate · wheel zoom · Ctrl+A all"
	help.modulate = Color(1, 1, 1, 0.7)
	brow.add_child(help)

	_mode = Label.new()
	_mode.set_anchors_preset(Control.PRESET_CENTER_TOP)
	_mode.offset_top = 44
	_mode.offset_left = -300
	_mode.offset_right = 300
	_mode.horizontal_alignment = HORIZONTAL_ALIGNMENT_CENTER
	_outline(_mode)
	add_child(_mode)
	_flash = Label.new()
	_flash.set_anchors_preset(Control.PRESET_CENTER_TOP)
	_flash.offset_top = 70
	_flash.offset_left = -300
	_flash.offset_right = 300
	_flash.horizontal_alignment = HORIZONTAL_ALIGNMENT_CENTER
	_outline(_flash)
	add_child(_flash)

	var fps := FPSLabel.new()
	add_child(fps)
	fps.position = Vector2(fps.position.x, 44)

	_result = PanelContainer.new()
	_result.add_theme_stylebox_override("panel", Gfx.panel_style())
	_result.set_anchors_preset(Control.PRESET_CENTER)
	_result.offset_left = -180
	_result.offset_right = 180
	_result.offset_top = -60
	_result.offset_bottom = 60
	var rbox := VBoxContainer.new()
	rbox.add_theme_constant_override("separation", 14)
	_result.add_child(rbox)
	_result_text = Label.new()
	_result_text.horizontal_alignment = HORIZONTAL_ALIGNMENT_CENTER
	_result_text.add_theme_font_size_override("font_size", 28)
	rbox.add_child(_result_text)
	var cont := Button.new()
	cont.name = "Continue"
	cont.text = "Continue"
	cont.pressed.connect(func() -> void: battle.continue_after_result())
	rbox.add_child(cont)
	_result.visible = false
	add_child(_result)


func _add_button(parent: Node, text: String, key: String, cb: Callable) -> void:
	var b := Button.new()
	b.text = text
	b.focus_mode = Control.FOCUS_NONE
	b.pressed.connect(cb)
	parent.add_child(b)
	_buttons[key] = b


func _outline(l: Label) -> void:
	l.mouse_filter = Control.MOUSE_FILTER_IGNORE
	l.add_theme_color_override("font_color", Color(0.05, 0.05, 0.05))
	l.add_theme_color_override("font_outline_color", Color(1, 1, 1))
	l.add_theme_constant_override("outline_size", 6)


func flash(msg: String) -> void:
	_flash.text = msg
	_flash_time = 2.5


func show_result(won: bool) -> void:
	_result_text.text = "Victory" if won else "Defeat"
	_result.visible = true


func _process(delta: float) -> void:
	_flash_time -= delta
	_flash.visible = _flash_time > 0.0
	var hs := battle.human_side
	var names: Array[String] = []
	for i in battle.setup.sides.size():
		names.append("%s: %d units" % [battle.setup.sides[i].name, battle.alive_units(i).size()])
	_top.text = "  %s   ·   %s" % [battle.setup.get("title", "Battle"), "   vs   ".join(names)]
	if hs >= 0:
		var counts := {}
		for u in battle.selected:
			counts[u.type.display_name] = counts.get(u.type.display_name, 0) + 1
		var parts: Array[String] = []
		for k in counts:
			parts.append("%d %s" % [counts[k], k])
		_info.text = "  Selected: %s      Walls left: %d" % [
			", ".join(parts) if not parts.is_empty() else "nothing", battle.walls_left[hs]]
		_buttons.attack_ground.disabled = not battle.selected.any(
				func(u: BattleUnit) -> bool: return u.has_indirect())
		_buttons.build.disabled = battle.walls_left[hs] <= 0
	_mode.text = {"attack_move": "Attack-move: left-click a destination",
		"attack_ground": "Fire at ground: left-click a target area",
		"build": "Build wall: left-click near your infantry (Shift to place several)",
		}.get(battle.mode, "")
	_overlay.queue_redraw()


func _draw_overlay() -> void:
	for u in battle.units:
		if not u.alive:
			continue
		var sp: Variant = battle.screen_pos(u)
		if sp == null:
			continue
		var p: Vector2 = sp as Vector2
		var w := 30.0
		var top := p + Vector2(-w * 0.5, -34)
		_overlay.draw_rect(Rect2(top, Vector2(w, 5)), Color(0, 0, 0, 0.6))
		var shade := 1.0 if u.side == battle.human_side or (battle.human_side < 0 and u.side == 0) else 0.15
		_overlay.draw_rect(Rect2(top + Vector2(1, 1), Vector2((w - 2) * u.health / u.max_health, 3)),
				Color(shade, shade, shade))
	if battle.is_dragging():
		var r := battle.drag_rect(_overlay.get_local_mouse_position())
		_overlay.draw_rect(r, Color(1, 1, 1, 0.12))
		_overlay.draw_rect(r, Color(1, 1, 1, 0.9), false, 1.5)
