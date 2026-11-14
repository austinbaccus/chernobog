class_name UnitData
extends RefCounted
## One unit belonging to an army. Persists across battles; if it dies in a
## battle it is removed from its army.

var id := 0
var type_id := ""
## Equipped weapons. Defaults to the type's loadout; the future equipment
## system will change this per unit.
var weapon_ids := PackedStringArray()


static func create(p_id: int, p_type_id: String) -> UnitData:
	var u := UnitData.new()
	u.id = p_id
	u.type_id = p_type_id
	u.weapon_ids = Catalog.unit_type(p_type_id).weapon_ids.duplicate()
	return u


func type() -> UnitTypeDef:
	return Catalog.unit_type(type_id)


func weapons() -> Array[WeaponDef]:
	var out: Array[WeaponDef] = []
	for w in weapon_ids:
		out.append(Catalog.weapon(w))
	return out
