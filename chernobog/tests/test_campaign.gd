extends TestCase


## Builds a tiny hand-made map: a row of grassland from (0,0) to (7,0).
func _strip(n := 8) -> CampaignState:
	var s := CampaignState.new()
	s.rng.seed = 1
	for q in n:
		var t := Tile.new()
		t.coord = Vector2i(q, 0)
		t.terrain = Terrain.Type.GRASSLAND
		s.tiles[t.coord] = t
	for i in 2:
		var p := PlayerState.new()
		p.index = i
		p.name = "P%d" % i
		p.is_ai = i == 1
		p.wealth = 1000
		s.players.append(p)
	return s


func test_generate_is_deterministic_and_fair() -> void:
	var a := MapGenerator.generate(42, 3)
	var b := MapGenerator.generate(42, 3)
	check_eq(a.tiles.size(), 26 * 18, "map size")
	var same := true
	for c in a.tiles:
		if a.tiles[c].terrain != b.tiles[c].terrain or a.tiles[c].has_city != b.tiles[c].has_city:
			same = false
	check(same, "same seed gives same map")
	check_eq(a.players.size(), 3, "players")
	check(not a.players[0].is_ai and a.players[1].is_ai, "human + CPUs")
	for p in a.players:
		check_eq(a.cities_of(p.index).size(), 1, "one capital each")
		check_eq(a.armies_of(p.index).size(), 1, "one army each")
		check(a.cities_of(p.index)[0].has_factory, "capital has factory")
	# Every city is reachable over land from the human capital.
	var start := a.cities_of(0)[0].coord
	var seen := {start: true}
	var stack: Array[Vector2i] = [start]
	while not stack.is_empty():
		var cur: Vector2i = stack.pop_back()
		for n in Hex.neighbors(cur):
			var t := a.tile_at(n)
			if t != null and t.is_passable() and not seen.has(n):
				seen[n] = true
				stack.append(n)
	for t in a.all_cities():
		check(seen.has(t.coord), "city %s reachable" % t.city_name)
	check(a.all_cities().size() >= 6, "enough cities")


func test_movement_costs_and_roads() -> void:
	var s := _strip()
	s.tiles[Vector2i(2, 0)].terrain = Terrain.Type.FOREST
	var army := s.create_army(0, Vector2i(0, 0), ["infantry"])
	check_eq(army.moves_left, 4.0, "infantry moves")
	var reach := s.reachable(army)
	# 1 (grass) + 2 (forest) + 1 = 4 -> reaches (3,0) but not (4,0).
	check(reach.has(Vector2i(3, 0)), "reach (3,0)")
	check(not reach.has(Vector2i(4, 0)), "can't reach (4,0)")
	for q in 8:
		s.tiles[Vector2i(q, 0)].has_road = true
	reach = s.reachable(army)
	check(reach.has(Vector2i(7, 0)), "roads extend reach")
	check_eq(s.move_cost(Vector2i(0, 0), Vector2i(1, 0)), 0.5, "road cost")
	s.tiles[Vector2i(1, 0)].has_road = false
	check_eq(s.move_cost(Vector2i(0, 0), Vector2i(1, 0)), 1.0, "road needs both tiles")


func test_water_blocks() -> void:
	var s := _strip()
	s.tiles[Vector2i(1, 0)].terrain = Terrain.Type.WATER
	var army := s.create_army(0, Vector2i(0, 0), ["tank"])
	var reach := s.reachable(army)
	check(not reach.has(Vector2i(2, 0)), "water blocks the strip")


func test_move_spends_points_and_claims() -> void:
	var s := _strip()
	var army := s.create_army(0, Vector2i(0, 0), ["infantry"])
	var res := s.move_army(army.id, Vector2i(2, 0))
	check(res.ok, "move ok")
	check_eq(army.coord, Vector2i(2, 0), "army moved")
	check_eq(army.moves_left, 2.0, "points spent")
	check_eq(s.tile_at(Vector2i(2, 0)).owner, 0, "tile claimed")
	check(not s.move_army(army.id, Vector2i(6, 0)).ok, "too far")
	s.current_player = 1
	check(not s.move_army(army.id, Vector2i(3, 0)).ok, "not your turn")


func test_attack_creates_battle_and_resolution() -> void:
	var s := _strip()
	var a := s.create_army(0, Vector2i(0, 0), ["infantry", "tank"])
	var d := s.create_army(1, Vector2i(3, 0), ["infantry"])
	s.tiles[Vector2i(3, 0)].has_city = true
	s.tiles[Vector2i(3, 0)].city_name = "Testville"
	s.tiles[Vector2i(3, 0)].owner = 1
	var res := s.move_army(a.id, Vector2i(3, 0))
	check(res.ok and res.has("battle"), "battle requested")
	check_eq(a.coord, Vector2i(2, 0), "attacker stops adjacent")
	check_eq(a.moves_left, 0.0, "attacking ends movement")
	var tank_id := a.units[1].id
	s.resolve_battle(a.id, d.id, true, [tank_id])
	check(not s.armies.has(d.id), "defender destroyed")
	check_eq(a.units.size(), 1, "dead units removed")
	check_eq(a.units[0].id, tank_id, "survivor kept")
	check_eq(a.coord, Vector2i(3, 0), "winner takes the tile")
	check_eq(s.tile_at(Vector2i(3, 0)).owner, 0, "city captured")
	check(s.players[1].eliminated, "P1 eliminated")
	check_eq(s.winner(), 0, "P0 wins")


func test_defender_win_destroys_attacker() -> void:
	var s := _strip()
	var a := s.create_army(0, Vector2i(0, 0), ["infantry"])
	var d := s.create_army(1, Vector2i(1, 0), ["tank"])
	var res := s.move_army(a.id, Vector2i(1, 0))
	s.resolve_battle(res.battle.attacker, res.battle.defender, false, [d.units[0].id])
	check(not s.armies.has(a.id), "attacker destroyed")
	check_eq(d.coord, Vector2i(1, 0), "defender stays")


func test_merge_armies() -> void:
	var s := _strip()
	var a := s.create_army(0, Vector2i(0, 0), ["infantry"])
	var b := s.create_army(0, Vector2i(1, 0), ["tank"])
	var res := s.move_army(a.id, Vector2i(1, 0))
	check(res.ok and res.get("merged_into") == b.id, "merged")
	check_eq(b.units.size(), 2, "units combined")
	check(not s.armies.has(a.id), "mover removed")


func test_build_and_recruit() -> void:
	var s := _strip()
	var t := s.tile_at(Vector2i(0, 0))
	check(s.can_build(t.coord, "road") != "", "can't build on unowned tile")
	t.owner = 0
	check(s.build(t.coord, "road"), "road built")
	check_eq(s.players[0].wealth, 975, "road cost")
	check(s.can_build(t.coord, "factory") != "", "factory needs a city")
	t.has_city = true
	check(s.recruit(t.coord, "infantry") == null, "recruit needs a factory")
	check(s.build(t.coord, "factory"), "factory built")
	check(s.build(t.coord, "bank"), "bank built")
	check_eq(s.players[0].wealth, 975 - 200 - 150, "building costs")
	var u := s.recruit(t.coord, "tank")
	check(u != null, "recruited")
	var army := s.army_at(t.coord)
	check(army != null and army.units.size() == 1, "army created in city")
	check_eq(army.moves_left, 0.0, "new army waits a turn")
	s.recruit(t.coord, "infantry")
	check_eq(army.units.size(), 2, "recruit joins existing army")
	s.players[0].wealth = 10
	check(s.can_recruit(t.coord, "tank") == "Not enough wealth", "wealth check")


func test_end_turn_income_and_reset() -> void:
	var s := _strip()
	var t := s.tile_at(Vector2i(0, 0))
	t.owner = 0
	t.has_city = true
	t.has_bank = true
	var army := s.create_army(0, Vector2i(5, 0), ["infantry"])
	s.create_army(1, Vector2i(7, 0), ["infantry"])
	army.moves_left = 0.0
	s.end_turn()
	check_eq(s.current_player, 1, "CPU's turn")
	s.end_turn()
	check_eq(s.current_player, 0, "back to P0")
	check_eq(s.turn, 2, "turn advanced")
	check_eq(s.players[0].wealth, 1000 + 150, "city + bank income")
	check_eq(army.moves_left, 4.0, "moves reset")


func test_auto_resolve_favors_stronger() -> void:
	var wins := 0
	for i in 40:
		var s := _strip()
		s.rng.seed = i
		var a := s.create_army(0, Vector2i(0, 0), ["tank", "tank", "tank", "infantry"])
		var d := s.create_army(1, Vector2i(1, 0), ["infantry"])
		var r := s.auto_resolve(a.id, d.id)
		if r.attacker_won:
			wins += 1
		var winner := a if r.attacker_won else d
		check(r.survivors.size() >= 1, "someone survives")
		for id in r.survivors:
			var found := false
			for u in winner.units:
				found = found or u.id == id
			check(found, "survivors belong to the winner")
	check(wins >= 34, "strong army usually wins (%d/40)" % wins)


func test_ai_only_campaign_progresses() -> void:
	# Three CPUs play each other with auto-resolve; the game must make progress
	# and never break invariants.
	var s := MapGenerator.generate(7, 3, 0)
	var start_cities := 3
	var counter := {"battles": 0}  # Lambdas capture locals by value.
	s.event_logged.connect(func(m: String) -> void:
		if m.contains("won the battle"):
			counter.battles += 1)
	for i in 120:
		if s.winner() >= 0:
			break
		var res := CampaignAI.take_turn(s, s.current_player)
		check(res.is_empty(), "no human battle requests")
		s.end_turn()
		for a in s.armies.values():
			check(a.units.size() > 0 and a.units.size() <= CampaignState.MAX_ARMY_UNITS, "army size valid")
			check(s.tile_at(a.coord).is_passable(), "army on land")
		var coords := {}
		for a in s.armies.values():
			check(not coords.has(a.coord), "one army per tile")
			coords[a.coord] = true
	var owned := 0
	for t in s.all_cities():
		if t.owner >= 0:
			owned += 1
	check(owned > start_cities, "AIs expanded (%d cities owned)" % owned)
	check(counter.battles > 0, "AIs fought (%d battles)" % counter.battles)
	print("       AI campaign: turn %d, winner %d, battles %d, owned cities %d" % [s.turn, s.winner(), counter.battles, owned])


func test_ai_attack_on_human_pauses_turn() -> void:
	var s := _strip()
	var h := s.create_army(0, Vector2i(2, 0), ["infantry"])
	var cpu := s.create_army(1, Vector2i(4, 0), ["tank", "tank", "tank"])
	s.current_player = 1
	var res := CampaignAI.take_turn(s, 1)
	check(res.has("battle"), "AI asks for a battle with the human")
	check_eq(res.battle.defender, h.id, "human defends")
	check_eq(res.battle.attacker, cpu.id, "CPU attacks")
	s.resolve_battle(cpu.id, h.id, true, [cpu.units[0].id])
	check(CampaignAI.take_turn(s, 1).is_empty(), "AI turn continues and finishes")
