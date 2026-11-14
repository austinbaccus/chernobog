class_name RTSCamera
extends Node3D
## Strategy camera: WASD/arrow keys pan, mouse wheel zooms, Q/E or middle
## mouse drag rotates (when allowed).

@export var pan_speed := 1.0
@export var min_distance := 8.0
@export var max_distance := 80.0
@export var distance := 30.0
@export var pitch_deg := 55.0
@export var allow_rotate := true
@export var bounds := Rect2(-100, -100, 200, 200)

var camera: Camera3D
var yaw := 0.0
var _rotating := false


func _ready() -> void:
	camera = Camera3D.new()
	camera.fov = 50.0
	camera.far = 1000.0
	add_child(camera)
	camera.make_current()
	_apply()


func _process(delta: float) -> void:
	var dir := Vector2.ZERO
	var ctrl := Input.is_key_pressed(KEY_CTRL) or Input.is_key_pressed(KEY_META)
	if not ctrl and not _text_focused():
		if Input.is_key_pressed(KEY_W) or Input.is_key_pressed(KEY_UP):
			dir.y -= 1
		if Input.is_key_pressed(KEY_S) or Input.is_key_pressed(KEY_DOWN):
			dir.y += 1
		if Input.is_key_pressed(KEY_A) or Input.is_key_pressed(KEY_LEFT):
			dir.x -= 1
		if Input.is_key_pressed(KEY_D) or Input.is_key_pressed(KEY_RIGHT):
			dir.x += 1
		if allow_rotate:
			if Input.is_key_pressed(KEY_Q):
				yaw += delta * 1.5
			if Input.is_key_pressed(KEY_E):
				yaw -= delta * 1.5
	if dir != Vector2.ZERO:
		var v := Vector3(dir.x, 0, dir.y).normalized().rotated(Vector3.UP, yaw)
		position += v * delta * pan_speed * distance * 1.2
	_apply()


func _text_focused() -> bool:
	var f := get_viewport().gui_get_focus_owner()
	return f is LineEdit or f is TextEdit


func _unhandled_input(event: InputEvent) -> void:
	if event is InputEventMouseButton:
		var mb := event as InputEventMouseButton
		if mb.pressed and mb.button_index == MOUSE_BUTTON_WHEEL_UP:
			distance = maxf(min_distance, distance * 0.9)
		elif mb.pressed and mb.button_index == MOUSE_BUTTON_WHEEL_DOWN:
			distance = minf(max_distance, distance * 1.1)
		elif mb.button_index == MOUSE_BUTTON_MIDDLE:
			_rotating = mb.pressed and allow_rotate
	elif event is InputEventMouseMotion and _rotating:
		yaw -= (event as InputEventMouseMotion).relative.x * 0.006


func focus(p: Vector3) -> void:
	position = Vector3(p.x, 0, p.z)
	_apply()


func _apply() -> void:
	position.x = clampf(position.x, bounds.position.x, bounds.end.x)
	position.z = clampf(position.z, bounds.position.y, bounds.end.y)
	rotation = Vector3(0, yaw, 0)
	if camera:
		var p := deg_to_rad(pitch_deg)
		camera.position = Vector3(0, sin(p) * distance, cos(p) * distance)
		camera.rotation = Vector3(-p, 0, 0)


## Intersects the mouse ray with the horizontal plane y = h.
func ground_point(screen_pos: Vector2, h := 0.0) -> Variant:
	var from := camera.project_ray_origin(screen_pos)
	var dir := camera.project_ray_normal(screen_pos)
	return Plane(Vector3.UP, h).intersects_ray(from, dir)
