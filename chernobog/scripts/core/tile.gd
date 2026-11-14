class_name Tile
extends RefCounted
## One hexagon of campaign territory.

var coord := Vector2i.ZERO
var terrain: int = Terrain.Type.GRASSLAND
## Owning player index, -1 = unclaimed.
var owner := -1
var has_city := false
var city_name := ""
var has_road := false
var has_factory := false
var has_bank := false


func is_passable() -> bool:
	return Terrain.is_passable(terrain)
