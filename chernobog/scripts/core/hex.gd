class_name Hex
extends RefCounted
## Axial hex-grid math (pointy-top hexagons laid out on the XZ plane).

const SQRT3 := 1.7320508075688772
const DIRECTIONS := [
	Vector2i(1, 0), Vector2i(1, -1), Vector2i(0, -1),
	Vector2i(-1, 0), Vector2i(-1, 1), Vector2i(0, 1),
]


static func neighbors(c: Vector2i) -> Array[Vector2i]:
	var out: Array[Vector2i] = []
	for d in DIRECTIONS:
		out.append(c + d)
	return out


static func distance(a: Vector2i, b: Vector2i) -> int:
	var dq := a.x - b.x
	var dr := a.y - b.y
	return (absi(dq) + absi(dq + dr) + absi(dr)) / 2


static func to_world(c: Vector2i, size: float) -> Vector3:
	return Vector3(size * SQRT3 * (c.x + c.y * 0.5), 0.0, size * 1.5 * c.y)


static func from_world(p: Vector3, size: float) -> Vector2i:
	var q := (SQRT3 / 3.0 * p.x - p.z / 3.0) / size
	var r := (2.0 / 3.0 * p.z) / size
	return round_axial(q, r)


static func round_axial(qf: float, rf: float) -> Vector2i:
	var sf := -qf - rf
	var q := roundf(qf)
	var r := roundf(rf)
	var s := roundf(sf)
	var dq := absf(q - qf)
	var dr := absf(r - rf)
	var ds := absf(s - sf)
	if dq > dr and dq > ds:
		q = -r - s
	elif dr > ds:
		r = -q - s
	return Vector2i(int(q), int(r))


## "odd-r" offset coordinates (col, row) -> axial (q, r).
static func offset_to_axial(col: int, row: int) -> Vector2i:
	return Vector2i(col - (row - (row & 1)) / 2, row)


static func axial_to_offset(c: Vector2i) -> Vector2i:
	return Vector2i(c.x + (c.y - (c.y & 1)) / 2, c.y)


## World-space corner offsets of a hex (relative to its centre), pointy-top.
static func corners(size: float) -> PackedVector3Array:
	var pts := PackedVector3Array()
	for i in 6:
		var a := deg_to_rad(60.0 * i + 30.0)
		pts.append(Vector3(cos(a) * size, 0.0, sin(a) * size))
	return pts
