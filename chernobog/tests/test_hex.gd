extends TestCase


func test_distance_and_neighbors() -> void:
	var c := Vector2i(3, -2)
	for n in Hex.neighbors(c):
		check_eq(Hex.distance(c, n), 1, "neighbor distance")
	check_eq(Hex.distance(Vector2i(0, 0), Vector2i(3, -3)), 3, "diagonal distance")
	check_eq(Hex.distance(Vector2i(0, 0), Vector2i(2, 2)), 4, "distance")


func test_world_round_trip() -> void:
	for q in range(-5, 6):
		for r in range(-5, 6):
			var c := Vector2i(q, r)
			var p := Hex.to_world(c, 1.3)
			check_eq(Hex.from_world(p, 1.3), c, "round trip %s" % c)
			# Points near the centre still map to the same hex.
			check_eq(Hex.from_world(p + Vector3(0.5, 0, 0.4), 1.3), c, "near centre %s" % c)


func test_offset_round_trip() -> void:
	for row in 6:
		for col in 6:
			var a := Hex.offset_to_axial(col, row)
			check_eq(Hex.axial_to_offset(a), Vector2i(col, row), "offset round trip")
