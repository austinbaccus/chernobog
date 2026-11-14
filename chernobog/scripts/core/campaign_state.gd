class_name CampaignState
extends RefCounted
## All campaign (turn-based, hex map) game rules. Pure data: no nodes, so it
## can be tested headlessly and later synced over the network.

signal event_logged(msg: String)

const MAX_ARMY_UNITS := 20
const CITY_INCOME := 50
const BANK_INCOME := 100
const ROAD_MOVE_COST := 0.5
const BUILD_COSTS := {"road": 25, "factory": 200, "bank": 150}

var width := 0
var height := 0
var tiles := {}  # Vector2i -> Tile
var players: Array[PlayerState] = []
var armies := {}  # int -> Army
var turn := 1
var current_player := 0
var next_army_id := 1
var next_unit_id := 1
var rng := RandomNumberGenerator.new()
var events: Array[String] = []
## Army ids the AI has finished with this turn.
var ai_done := {}
## Player index -> turn number when the AI last ran its economy.
var ai_economy_turn := {}


func log_event(msg: String) -> void:
	events.append(msg)
	if events.size() > 200:
		events.pop_front()
	event_logged.emit(msg)


# --- Queries ---------------------------------------------------------------

func tile_at(c: Vector2i) -> Tile:
	return tiles.get(c)


func army_at(c: Vector2i) -> Army:
	for a in armies.values():
		if a.coord == c:
			return a
	return null


func get_army(id: int) -> Army:
	return armies.get(id)


func armies_of(p: int) -> Array[Army]:
	var out: Array[Army] = []
	for a in armies.values():
		if a.owner == p:
			out.append(a)
	return out


func cities_of(p: int) -> Array[Tile]:
	var out: Array[Tile] = []
	for t in tiles.values():
		if t.has_city and t.owner == p:
			out.append(t)
	return out


func all_cities() -> Array[Tile]:
	var out: Array[Tile] = []
	for t in tiles.values():
		if t.has_city:
			out.append(t)
	return out


func income_of(p: int) -> int:
	var total := 0
	for t in cities_of(p):
		total += CITY_INCOME
		if t.has_bank:
			total += BANK_INCOME
	return total


func human_player() -> int:
	for p in players:
		if not p.is_ai:
			return p.index
	return -1


func is_human(p: int) -> bool:
	return p >= 0 and p < players.size() and not players[p].is_ai


# --- Movement --------------------------------------------------------------

## Cost to step from one tile onto an adjacent one. Roads only help when
## both tiles have a road.
func move_cost(from: Vector2i, to: Vector2i) -> float:
	var t := tile_at(to)
	if t == null or not t.is_passable():
		return INF
	var f := tile_at(from)
	if f != null and f.has_road and t.has_road:
		return ROAD_MOVE_COST
	return Terrain.move_cost(t.terrain)


## Dijkstra over the tiles this army can reach this turn.
## Returns coord -> {cost, prev, kind} where kind is "start", "move",
## "merge" (own army there) or "attack" (enemy army there).
func reachable(army: Army) -> Dictionary:
	var result := {army.coord: {"cost": 0.0, "prev": army.coord, "kind": "start"}}
	var frontier: Array[Vector2i] = [army.coord]
	var budget := army.moves_left + 0.0001
	while not frontier.is_empty():
		# Pop the cheapest frontier node (maps are small; linear scan is fine).
		var best_i := 0
		for i in range(1, frontier.size()):
			if result[frontier[i]].cost < result[frontier[best_i]].cost:
				best_i = i
		var cur: Vector2i = frontier[best_i]
		frontier.remove_at(best_i)
		var cur_cost: float = result[cur].cost
		for n in Hex.neighbors(cur):
			var t := tile_at(n)
			if t == null or not t.is_passable():
				continue
			var other := army_at(n)
			if other != null and other != army:
				if other.owner == army.owner:
					var step := move_cost(cur, n)
					if cur_cost + step <= budget \
							and army.units.size() + other.units.size() <= MAX_ARMY_UNITS:
						if not result.has(n) or result[n].cost > cur_cost + step:
							result[n] = {"cost": cur_cost + step, "prev": cur, "kind": "merge"}
				else:
					# Attacking needs any movement left once adjacent.
					if cur_cost < army.moves_left:
						if not result.has(n) or result[n].cost > cur_cost:
							result[n] = {"cost": cur_cost, "prev": cur, "kind": "attack"}
				continue
			var c := cur_cost + move_cost(cur, n)
			if c > budget:
				continue
			if not result.has(n) or result[n].cost > c:
				result[n] = {"cost": c, "prev": cur, "kind": "move"}
				frontier.append(n)
	return result


func path_to(army: Army, dest: Vector2i, reach: Dictionary = {}) -> Array[Vector2i]:
	if reach.is_empty():
		reach = reachable(army)
	var path: Array[Vector2i] = []
	if not reach.has(dest):
		return path
	var c := dest
	while c != army.coord:
		path.push_front(c)
		c = reach[c].prev
	return path


## Moves an army. Returns {ok, reason?, battle?, merged_into?}.
## If the destination holds an enemy army the mover stops next to it and a
## battle request is returned: {attacker, defender, coord}.
func move_army(army_id: int, dest: Vector2i) -> Dictionary:
	var army := get_army(army_id)
	if army == null:
		return {"ok": false, "reason": "No such army"}
	if army.owner != current_player:
		return {"ok": false, "reason": "Not your turn"}
	if dest == army.coord:
		return {"ok": false, "reason": "Already there"}
	var reach := reachable(army)
	if not reach.has(dest):
		return {"ok": false, "reason": "Out of reach"}
	var info: Dictionary = reach[dest]
	match info.kind:
		"move":
			army.coord = dest
			army.moves_left = maxf(0.0, army.moves_left - info.cost)
			claim(dest, army.owner)
			return {"ok": true}
		"merge":
			var target := army_at(dest)
			target.units.append_array(army.units)
			target.moves_left = minf(target.moves_left, maxf(0.0, army.moves_left - info.cost))
			armies.erase(army.id)
			return {"ok": true, "merged_into": target.id}
		"attack":
			var defender := army_at(dest)
			var stand: Vector2i = info.prev
			if stand != army.coord:
				army.coord = stand
				claim(stand, army.owner)
			army.moves_left = 0.0
			log_event("%s attacks %s at %s" % [
				players[army.owner].name, "you" if players[defender.owner].name == "You" \
				else players[defender.owner].name, _place_name(dest)])
			return {"ok": true, "battle": {
				"attacker": army.id, "defender": defender.id, "coord": dest}}
	return {"ok": false, "reason": "Invalid move"}


func claim(c: Vector2i, p: int) -> void:
	var t := tile_at(c)
	if t == null or t.owner == p:
		return
	var prev := t.owner
	t.owner = p
	if t.has_city:
		if prev >= 0:
			log_event("%s captured %s from %s" % [players[p].name, t.city_name,
					"you" if players[prev].name == "You" else players[prev].name])
		else:
			log_event("%s took %s" % [players[p].name, t.city_name])
		update_eliminations()


func possessive(p: int) -> String:
	var n := players[p].name
	return "your" if n == "You" else n + "'s"


func _place_name(c: Vector2i) -> String:
	var t := tile_at(c)
	if t != null and t.has_city:
		return t.city_name
	return "(%d, %d)" % [c.x, c.y]


# --- Battles ---------------------------------------------------------------

## Applies a battle's outcome. survivors holds the ids of every unit (from
## either army) still alive. The losing army is destroyed; a winning
## attacker moves onto the contested tile and takes it.
func resolve_battle(attacker_id: int, defender_id: int, attacker_won: bool,
		survivors: Array) -> void:
	var attacker := get_army(attacker_id)
	var defender := get_army(defender_id)
	if attacker == null or defender == null:
		return
	var alive := {}
	for id in survivors:
		alive[int(id)] = true
	var winner: Army = attacker if attacker_won else defender
	var loser: Army = defender if attacker_won else attacker
	var kept: Array[UnitData] = []
	for u in winner.units:
		if alive.has(u.id):
			kept.append(u)
	var lost := winner.units.size() - kept.size()
	winner.units = kept
	var site := defender.coord
	armies.erase(loser.id)
	log_event("%s won the battle at %s (lost %d unit%s); %s army was destroyed" % [
		players[winner.owner].name, _place_name(site), lost, "" if lost == 1 else "s",
		possessive(loser.owner)])
	if winner.units.is_empty():
		armies.erase(winner.id)
	elif attacker_won:
		attacker.coord = site
		claim(site, attacker.owner)
	update_eliminations()


## Resolves a battle without fighting it. Returns {attacker_won, survivors}.
func auto_resolve(attacker_id: int, defender_id: int) -> Dictionary:
	var attacker := get_army(attacker_id)
	var defender := get_army(defender_id)
	var t := tile_at(defender.coord)
	var a := attacker.strength()
	var d: float = defender.strength() * Terrain.DEFENSE.get(t.terrain, 1.0) \
			* (1.2 if t.has_city else 1.0)
	var p_attack := (a * a) / maxf(0.001, a * a + d * d)
	var attacker_won := rng.randf() < p_attack
	var winner: Army = attacker if attacker_won else defender
	var ws: float = a if attacker_won else d
	var ls: float = d if attacker_won else a
	var loss_chance := clampf(ls / maxf(ws, 0.001) * 0.6, 0.05, 0.9)
	var survivors: Array[int] = []
	for u in winner.units:
		if rng.randf() >= loss_chance:
			survivors.append(u.id)
	if survivors.is_empty():
		survivors.append(winner.units[0].id)
	return {"attacker_won": attacker_won, "survivors": survivors}


# --- Building & recruiting -------------------------------------------------

func build_cost(kind: String) -> int:
	return BUILD_COSTS.get(kind, 0)


## Returns "" if allowed, otherwise the reason it is not.
func can_build(c: Vector2i, kind: String) -> String:
	var t := tile_at(c)
	if t == null:
		return "No tile"
	if t.owner != current_player:
		return "You don't own this tile"
	if players[current_player].wealth < build_cost(kind):
		return "Not enough wealth"
	match kind:
		"road":
			if not t.is_passable():
				return "Can't build on water"
			if t.has_road:
				return "Already has a road"
		"factory":
			if not t.has_city:
				return "Needs a city"
			if t.has_factory:
				return "Already has a factory"
		"bank":
			if not t.has_city:
				return "Needs a city"
			if t.has_bank:
				return "Already has a bank"
		_:
			return "Unknown building"
	return ""


func build(c: Vector2i, kind: String) -> bool:
	if can_build(c, kind) != "":
		return false
	var t := tile_at(c)
	players[current_player].wealth -= build_cost(kind)
	match kind:
		"road":
			t.has_road = true
		"factory":
			t.has_factory = true
		"bank":
			t.has_bank = true
	return true


func can_recruit(c: Vector2i, type_id: String) -> String:
	var t := tile_at(c)
	var ut := Catalog.unit_type(type_id)
	if t == null or ut == null:
		return "Invalid"
	if t.owner != current_player or not t.has_city:
		return "Needs one of your cities"
	if not t.has_factory:
		return "Needs a factory"
	if players[current_player].wealth < ut.cost:
		return "Not enough wealth"
	var a := army_at(c)
	if a != null:
		if a.owner != current_player:
			return "Enemy army present"
		if a.units.size() >= MAX_ARMY_UNITS:
			return "Army is full"
	return ""


## Recruits a unit into the army in that city (creating one if needed).
## New armies can't move until next turn.
func recruit(c: Vector2i, type_id: String) -> UnitData:
	if can_recruit(c, type_id) != "":
		return null
	players[current_player].wealth -= Catalog.unit_type(type_id).cost
	var a := army_at(c)
	if a == null:
		a = create_army(current_player, c, [])
		a.moves_left = 0.0
	var u := UnitData.create(next_unit_id, type_id)
	next_unit_id += 1
	a.units.append(u)
	return u


func create_army(owner: int, c: Vector2i, type_ids: Array) -> Army:
	var a := Army.new()
	a.id = next_army_id
	next_army_id += 1
	a.owner = owner
	a.coord = c
	for tid in type_ids:
		a.units.append(UnitData.create(next_unit_id, tid))
		next_unit_id += 1
	a.moves_left = a.max_moves()
	armies[a.id] = a
	return a


# --- Turns -----------------------------------------------------------------

func begin_player_turn(p: int, give_income: bool) -> void:
	if give_income:
		players[p].wealth += income_of(p)
	for a in armies_of(p):
		a.moves_left = a.max_moves()
	for id in ai_done.keys():
		if armies.has(id) and armies[id].owner == p:
			ai_done.erase(id)


func end_turn() -> void:
	if winner() >= 0:
		return
	for _i in players.size():
		current_player = (current_player + 1) % players.size()
		if current_player == 0:
			turn += 1
		if not players[current_player].eliminated:
			break
	begin_player_turn(current_player, true)


func update_eliminations() -> void:
	for p in players:
		if p.eliminated:
			continue
		if cities_of(p.index).is_empty() and armies_of(p.index).is_empty():
			p.eliminated = true
			log_event("You have been eliminated" if p.name == "You" else "%s has been eliminated" % p.name)


## Index of the last player standing, or -1 while the war goes on.
func winner() -> int:
	var alive: Array[int] = []
	for p in players:
		if not p.eliminated:
			alive.append(p.index)
	return alive[0] if alive.size() == 1 else -1
