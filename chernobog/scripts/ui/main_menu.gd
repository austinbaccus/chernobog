extends Control
## Title screen: start a campaign or a quick battle, display settings.

var _cpus: OptionButton
var _seed: LineEdit
var _vsync: CheckBox
var _fps: OptionButton

const FPS_CHOICES := [0, 60, 120, 144, 240]


func _ready() -> void:
	set_anchors_preset(Control.PRESET_FULL_RECT)
	var bg := ColorRect.new()
	bg.color = Color(0.9, 0.9, 0.9)
	bg.set_anchors_preset(Control.PRESET_FULL_RECT)
	add_child(bg)
	var center := CenterContainer.new()
	center.set_anchors_preset(Control.PRESET_FULL_RECT)
	add_child(center)
	var panel := PanelContainer.new()
	panel.add_theme_stylebox_override("panel", Gfx.panel_style())
	center.add_child(panel)
	var box := VBoxContainer.new()
	box.add_theme_constant_override("separation", 12)
	box.custom_minimum_size = Vector2(360, 0)
	panel.add_child(box)

	var title := Label.new()
	title.text = "CHERNOBOG"
	title.horizontal_alignment = HORIZONTAL_ALIGNMENT_CENTER
	title.add_theme_font_size_override("font_size", 44)
	box.add_child(title)
	var sub := Label.new()
	sub.text = "v0.1"
	sub.horizontal_alignment = HORIZONTAL_ALIGNMENT_CENTER
	sub.modulate = Color(1, 1, 1, 0.6)
	box.add_child(sub)

	var row := HBoxContainer.new()
	box.add_child(row)
	row.add_child(_label("Opponents"))
	_cpus = OptionButton.new()
	for i in [1, 2, 3]:
		_cpus.add_item("%d CPU" % i, i)
	_cpus.size_flags_horizontal = Control.SIZE_EXPAND_FILL
	row.add_child(_cpus)

	row = HBoxContainer.new()
	box.add_child(row)
	row.add_child(_label("Map seed"))
	_seed = LineEdit.new()
	_seed.text = str(randi() % 100000)
	_seed.size_flags_horizontal = Control.SIZE_EXPAND_FILL
	row.add_child(_seed)

	var start := _button("New campaign", box)
	start.name = "NewCampaign"
	start.pressed.connect(func() -> void:
		Game.new_campaign(_cpus.get_selected_id(), int(_seed.text)))
	var quick := _button("Quick battle", box)
	quick.name = "QuickBattle"
	quick.pressed.connect(Game.start_quick_battle)

	box.add_child(HSeparator.new())
	_vsync = CheckBox.new()
	_vsync.text = "VSync"
	_vsync.button_pressed = Game.settings.vsync
	_vsync.toggled.connect(func(on: bool) -> void:
		Game.settings.vsync = on
		Game.apply_settings())
	box.add_child(_vsync)
	row = HBoxContainer.new()
	box.add_child(row)
	row.add_child(_label("Max FPS"))
	_fps = OptionButton.new()
	for f in FPS_CHOICES:
		_fps.add_item("Unlimited" if f == 0 else str(f), f)
	_fps.select(FPS_CHOICES.find(Game.settings.max_fps))
	_fps.size_flags_horizontal = Control.SIZE_EXPAND_FILL
	_fps.item_selected.connect(func(i: int) -> void:
		Game.settings.max_fps = FPS_CHOICES[i]
		Game.apply_settings())
	row.add_child(_fps)
	var hint := Label.new()
	hint.text = "F11 fullscreen · F3 FPS counter"
	hint.modulate = Color(1, 1, 1, 0.6)
	hint.horizontal_alignment = HORIZONTAL_ALIGNMENT_CENTER
	box.add_child(hint)
	_button("Quit", box).pressed.connect(func() -> void: get_tree().quit())


func _label(t: String) -> Label:
	var l := Label.new()
	l.text = t
	l.custom_minimum_size = Vector2(110, 0)
	return l


func _button(t: String, parent: Node) -> Button:
	var b := Button.new()
	b.text = t
	b.custom_minimum_size = Vector2(0, 36)
	parent.add_child(b)
	return b
