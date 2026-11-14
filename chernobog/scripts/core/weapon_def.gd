class_name WeaponDef
extends Resource
## A weapon a unit can carry. Units may carry several weapons; a future
## equipment system will swap these per unit (see UnitData.weapon_ids).

@export var id := ""
@export var display_name := ""
@export var damage := 10.0
## 0..1 chance to hit at point-blank range (falls off with distance).
@export var accuracy := 0.6
@export var range := 40.0
@export var min_range := 0.0
## Seconds between shots.
@export var cooldown := 1.0
## Indirect weapons (artillery) fire in an arc: no line of sight needed and
## they can target a ground location.
@export var indirect := false
@export var splash_radius := 0.0
## Shell speed in m/s for indirect fire.
@export var projectile_speed := 60.0


static func make(p_id: String, p_name: String, props: Dictionary) -> WeaponDef:
	var w := WeaponDef.new()
	w.id = p_id
	w.display_name = p_name
	for k in props:
		w.set(k, props[k])
	return w
