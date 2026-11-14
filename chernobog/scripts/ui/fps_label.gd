class_name FPSLabel
extends Label
## Top-right FPS counter, toggled with F3.


func _ready() -> void:
	set_anchors_preset(Control.PRESET_TOP_RIGHT)
	position = Vector2(-90, 6)
	size = Vector2(84, 20)
	horizontal_alignment = HORIZONTAL_ALIGNMENT_RIGHT
	mouse_filter = Control.MOUSE_FILTER_IGNORE
	add_theme_color_override("font_color", Color(0.1, 0.1, 0.1))
	add_theme_color_override("font_outline_color", Color(1, 1, 1))
	add_theme_constant_override("outline_size", 4)


func _process(_d: float) -> void:
	var show_it: bool = true
	var game := get_node_or_null("/root/Game")
	if game:
		show_it = game.settings.show_fps
	visible = show_it
	if show_it:
		text = "%d FPS" % Engine.get_frames_per_second()
