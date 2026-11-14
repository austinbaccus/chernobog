class_name Terrain
extends RefCounted
## Campaign terrain types and their properties.

enum Type { WATER, GRASSLAND, FOREST, MOUNTAIN, DESERT }

const NAMES := {
	Type.WATER: "Water",
	Type.GRASSLAND: "Grassland",
	Type.FOREST: "Forest",
	Type.MOUNTAIN: "Mountain",
	Type.DESERT: "Desert",
}

## Movement points needed to enter a tile. INF = impassable.
const MOVE_COST := {
	Type.WATER: INF,
	Type.GRASSLAND: 1.0,
	Type.FOREST: 2.0,
	Type.MOUNTAIN: 3.0,
	Type.DESERT: 1.0,
}

## Grayscale shade used to draw the tile.
const SHADE := {
	Type.WATER: 0.32,
	Type.GRASSLAND: 0.70,
	Type.FOREST: 0.56,
	Type.MOUNTAIN: 0.80,
	Type.DESERT: 0.88,
}

## Height of the tile prism on the campaign map.
const HEIGHT := {
	Type.WATER: 0.06,
	Type.GRASSLAND: 0.2,
	Type.FOREST: 0.24,
	Type.MOUNTAIN: 0.4,
	Type.DESERT: 0.18,
}

## Defensive multiplier used by auto-resolve.
const DEFENSE := {
	Type.WATER: 1.0,
	Type.GRASSLAND: 1.0,
	Type.FOREST: 1.15,
	Type.MOUNTAIN: 1.3,
	Type.DESERT: 1.0,
}


static func name_of(t: int) -> String:
	return NAMES.get(t, "?")


static func move_cost(t: int) -> float:
	return MOVE_COST.get(t, INF)


static func is_passable(t: int) -> bool:
	return t != Type.WATER
