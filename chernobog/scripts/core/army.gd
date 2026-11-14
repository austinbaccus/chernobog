class_name Army
extends RefCounted
## A group of units that moves around the campaign map together.

var id := 0
var owner := 0
var coord := Vector2i.ZERO
var units: Array[UnitData] = []
var moves_left := 0.0


func max_moves() -> float:
	if units.is_empty():
		return 0.0
	var m := INF
	for u in units:
		m = minf(m, u.type().campaign_moves)
	return m


func strength() -> float:
	var s := 0.0
	for u in units:
		s += u.type().power
	return s


func unit_counts() -> Dictionary:
	var counts := {}
	for u in units:
		counts[u.type_id] = counts.get(u.type_id, 0) + 1
	return counts


func describe() -> String:
	var counts := unit_counts()
	var parts: Array[String] = []
	for id in Catalog.unit_type_ids():
		if counts.has(id):
			parts.append("%d %s" % [counts[id], Catalog.unit_type(id).display_name])
	return ", ".join(parts)
