class_name Catalog
extends RefCounted
## Registry of every weapon and unit type in the game.

static var _weapons := {}
static var _unit_types := {}
static var _order: Array[String] = []


static func _ensure() -> void:
	if not _unit_types.is_empty():
		return
	_add_weapon(WeaponDef.make("rifle", "Rifles", {
		"damage": 7.0, "accuracy": 0.6, "range": 40.0, "cooldown": 1.0}))
	_add_weapon(WeaponDef.make("cannon", "Tank cannon", {
		"damage": 55.0, "accuracy": 0.55, "range": 60.0, "cooldown": 4.0}))
	_add_weapon(WeaponDef.make("mg", "Machine gun", {
		"damage": 5.0, "accuracy": 0.5, "range": 35.0, "cooldown": 0.5}))
	_add_weapon(WeaponDef.make("howitzer", "Howitzer", {
		"damage": 70.0, "accuracy": 0.75, "range": 150.0, "min_range": 20.0,
		"cooldown": 6.0, "indirect": true, "splash_radius": 6.0,
		"projectile_speed": 55.0}))

	_add_type(UnitTypeDef.make("infantry", "Infantry", {
		"cost": 50, "campaign_moves": 4.0, "speed": 4.0, "max_health": 100.0,
		"weapon_ids": PackedStringArray(["rifle"]), "member_count": 4,
		"member_size": Vector3(0.7, 1.1, 0.7), "can_build_fortifications": true,
		"power": 1.0}))
	_add_type(UnitTypeDef.make("tank", "Tank", {
		"cost": 150, "campaign_moves": 5.0, "speed": 8.0, "max_health": 400.0,
		"weapon_ids": PackedStringArray(["cannon", "mg"]), "member_count": 1,
		"member_size": Vector3(3.0, 1.3, 5.0), "power": 3.0}))
	_add_type(UnitTypeDef.make("artillery", "Artillery", {
		"cost": 120, "campaign_moves": 3.0, "speed": 3.0, "max_health": 120.0,
		"weapon_ids": PackedStringArray(["howitzer"]), "member_count": 1,
		"member_size": Vector3(2.0, 1.2, 3.0), "power": 2.2}))


static func _add_weapon(w: WeaponDef) -> void:
	_weapons[w.id] = w


static func _add_type(t: UnitTypeDef) -> void:
	_unit_types[t.id] = t
	_order.append(t.id)


static func weapon(id: String) -> WeaponDef:
	_ensure()
	return _weapons.get(id)


static func unit_type(id: String) -> UnitTypeDef:
	_ensure()
	return _unit_types.get(id)


static func unit_type_ids() -> Array[String]:
	_ensure()
	return _order.duplicate()
