class_name MapGenerator
extends RefCounted
## Builds a new random campaign: terrain, cities, players and starting armies.

const CITY_NAMES := [
	"Avalon", "Brest", "Corin", "Dorn", "Elm", "Ferro", "Galt", "Hale",
	"Istra", "Jory", "Kesh", "Lunt", "Morrow", "Nyx", "Orin", "Pell",
	"Quarry", "Rook", "Sable", "Tarn", "Ulm", "Vane", "Wyck", "Yarrow",
]
const PLAYER_SHADES := [0.97, 0.06, 0.45, 0.72]
const STARTING_WEALTH := 400
const STARTING_ARMY := ["infantry", "infantry", "infantry", "tank", "artillery"]


static func generate(seed: int, num_players: int, num_humans := 1,
		width := 26, height := 18) -> CampaignState:
	var s := CampaignState.new()
	s.rng.seed = seed
	s.width = width
	s.height = height

	var elev := FastNoiseLite.new()
	elev.seed = seed
	elev.frequency = 0.09
	var moist := FastNoiseLite.new()
	moist.seed = seed + 7
	moist.frequency = 0.12
	for row in height:
		for col in width:
			var c := Hex.offset_to_axial(col, row)
			var t := Tile.new()
			t.coord = c
			var x := float(col) + (0.5 if row & 1 else 0.0)
			var y := float(row) * 0.866
			var dx := absf(col / (width - 1.0) * 2.0 - 1.0)
			var dy := absf(row / (height - 1.0) * 2.0 - 1.0)
			var edge := maxf(dx, dy)
			var e := elev.get_noise_2d(x, y) * 0.9 + 0.25 - pow(edge, 4.0) * 0.9
			var m := moist.get_noise_2d(x, y)
			if e < -0.08:
				t.terrain = Terrain.Type.WATER
			elif e > 0.42:
				t.terrain = Terrain.Type.MOUNTAIN
			elif m > 0.18:
				t.terrain = Terrain.Type.FOREST
			elif m < -0.22:
				t.terrain = Terrain.Type.DESERT
			else:
				t.terrain = Terrain.Type.GRASSLAND
			s.tiles[c] = t

	_keep_largest_landmass(s)
	var cities := _place_cities(s, num_players * 3 + 4)
	var capitals := _pick_capitals(s, cities, num_players)

	for i in num_players:
		var p := PlayerState.new()
		p.index = i
		p.is_ai = i >= num_humans
		p.name = "You" if (num_humans == 1 and i == 0) else ("Player %d" % (i + 1) if not p.is_ai else "CPU %d" % (i - num_humans + 1))
		p.wealth = STARTING_WEALTH
		p.shade = PLAYER_SHADES[i % PLAYER_SHADES.size()]
		s.players.append(p)
		var cap: Tile = capitals[i]
		cap.owner = i
		cap.has_factory = true
		s.create_army(i, cap.coord, STARTING_ARMY)
	s.begin_player_turn(0, false)
	return s


static func _keep_largest_landmass(s: CampaignState) -> void:
	var seen := {}
	var best: Array[Vector2i] = []
	for c in s.tiles:
		if seen.has(c) or not s.tiles[c].is_passable():
			continue
		var comp: Array[Vector2i] = []
		var stack: Array[Vector2i] = [c]
		seen[c] = true
		while not stack.is_empty():
			var cur: Vector2i = stack.pop_back()
			comp.append(cur)
			for n in Hex.neighbors(cur):
				var t: Tile = s.tiles.get(n)
				if t != null and t.is_passable() and not seen.has(n):
					seen[n] = true
					stack.append(n)
		if comp.size() > best.size():
			best = comp
	var keep := {}
	for c in best:
		keep[c] = true
	for c in s.tiles:
		if not keep.has(c):
			s.tiles[c].terrain = Terrain.Type.WATER


static func _place_cities(s: CampaignState, count: int) -> Array[Tile]:
	var candidates: Array[Tile] = []
	for t in s.tiles.values():
		if t.is_passable() and t.terrain != Terrain.Type.MOUNTAIN:
			candidates.append(t)
	# Deterministic shuffle using the campaign RNG.
	for i in range(candidates.size() - 1, 0, -1):
		var j := s.rng.randi_range(0, i)
		var tmp := candidates[i]
		candidates[i] = candidates[j]
		candidates[j] = tmp
	var cities: Array[Tile] = []
	var min_dist := 4
	while cities.size() < count and min_dist >= 1:
		for t in candidates:
			if cities.size() >= count:
				break
			if t.has_city:
				continue
			var ok := true
			for c in cities:
				if Hex.distance(c.coord, t.coord) < min_dist:
					ok = false
					break
			if ok:
				t.has_city = true
				t.has_road = true
				t.city_name = CITY_NAMES[cities.size() % CITY_NAMES.size()]
				cities.append(t)
		min_dist -= 1
	return cities


## Picks spread-out capitals: start with the two cities farthest apart, then
## repeatedly add the city farthest from all chosen ones.
static func _pick_capitals(_s: CampaignState, cities: Array[Tile], n: int) -> Array[Tile]:
	var chosen: Array[Tile] = []
	var best_d := -1
	for a in cities:
		for b in cities:
			var d := Hex.distance(a.coord, b.coord)
			if d > best_d:
				best_d = d
				chosen = [a, b]
	if n == 1:
		chosen.resize(1)
	while chosen.size() < n:
		var far: Tile = null
		var far_d := -1
		for c in cities:
			if c in chosen:
				continue
			var md := 1 << 30
			for k in chosen:
				md = mini(md, Hex.distance(c.coord, k.coord))
			if md > far_d:
				far_d = md
				far = c
		chosen.append(far)
	return chosen
