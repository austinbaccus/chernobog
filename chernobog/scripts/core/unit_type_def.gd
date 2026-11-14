class_name UnitTypeDef
extends Resource
## Static definition of a unit type (stats shared by every unit of that type).

@export var id := ""
@export var display_name := ""
@export var cost := 50
## Tiles' worth of movement points per campaign turn.
@export var campaign_moves := 4.0
## Battle movement speed in m/s.
@export var speed := 4.0
@export var max_health := 100.0
@export var weapon_ids := PackedStringArray()
## How many objects make up the unit in battle (e.g. a squad of infantry).
@export var member_count := 1
@export var member_size := Vector3.ONE
@export var can_build_fortifications := false
## Rough combat value used by auto-resolve and the campaign AI.
@export var power := 1.0


static func make(p_id: String, p_name: String, props: Dictionary) -> UnitTypeDef:
	var t := UnitTypeDef.new()
	t.id = p_id
	t.display_name = p_name
	for k in props:
		t.set(k, props[k])
	return t
