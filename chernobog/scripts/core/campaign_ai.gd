class_name CampaignAI
extends RefCounted
## Simple CPU opponent for the campaign map.
##
## take_turn() performs actions until the AI is done ({} returned) or until
## it attacks a human player, in which case it returns {"battle": {...}} so
## the game can let the human fight it. Call take_turn() again afterwards to
## let the AI continue its turn.

const RECRUIT_WEIGHTS := {"infantry": 5, "tank": 3, "artillery": 2}
const ARMY_TARGET_SIZE := 10


static func take_turn(s: CampaignState, p: int) -> Dictionary:
	if s.ai_economy_turn.get(p, -1) != s.turn:
		s.ai_economy_turn[p] = s.turn
		_economy(s, p)
	for army in s.armies_of(p):
		if not s.armies.has(army.id) or s.ai_done.has(army.id):
			continue
		s.ai_done[army.id] = true
		var res := _move_army(s, army)
		if res.has("battle"):
			var b: Dictionary = res.battle
			var defender := s.get_army(b.defender)
			if s.is_human(defender.owner):
				return {"battle": b}
			var outcome := s.auto_resolve(b.attacker, b.defender)
			s.resolve_battle(b.attacker, b.defender, outcome.attacker_won, outcome.survivors)
	return {}


static func _economy(s: CampaignState, p: int) -> void:
	var player := s.players[p]
	var cities := s.cities_of(p)
	var factories := 0
	for c in cities:
		if c.has_factory:
			factories += 1
	# Banks first when rich enough, a second factory later.
	for c in cities:
		if not c.has_bank and player.wealth >= s.build_cost("bank") + 100:
			s.build(c.coord, "bank")
	if factories < 2:
		for c in cities:
			if not c.has_factory and player.wealth >= s.build_cost("factory") + 150:
				s.build(c.coord, "factory")
				break
	for c in cities:
		if not c.has_factory:
			continue
		var guard := 0
		while guard < 10:
			guard += 1
			var a := s.army_at(c.coord)
			var target_size := CampaignState.MAX_ARMY_UNITS if player.wealth > 1500 else ARMY_TARGET_SIZE
			if a != null and a.units.size() >= target_size:
				break
			var tid := _pick_unit_type(s)
			if s.can_recruit(c.coord, tid) != "":
				break
			s.recruit(c.coord, tid)


static func _pick_unit_type(s: CampaignState) -> String:
	var total := 0
	for k in RECRUIT_WEIGHTS:
		total += RECRUIT_WEIGHTS[k]
	var roll := s.rng.randi_range(1, total)
	for k in RECRUIT_WEIGHTS:
		roll -= RECRUIT_WEIGHTS[k]
		if roll <= 0:
			return k
	return "infantry"


static func _move_army(s: CampaignState, army: Army) -> Dictionary:
	if army.moves_left <= 0.0:
		return {}
	var here := s.tile_at(army.coord)
	# Small armies sitting in a factory city wait to grow.
	if here.has_city and here.has_factory and army.units.size() < 4 \
			and s.players[army.owner].wealth >= 50:
		return {}
	var reach := s.reachable(army)
	# Attack a reachable enemy army we're likely to beat.
	var best_attack := Vector2i.MAX
	var best_ratio := 0.0
	for c in reach:
		if reach[c].kind != "attack":
			continue
		var enemy := s.army_at(c)
		var ratio := army.strength() / maxf(0.1, enemy.strength())
		if ratio >= 1.0 and ratio > best_ratio:
			best_ratio = ratio
			best_attack = c
	if best_attack != Vector2i.MAX:
		return s.move_army(army.id, best_attack)
	# Pick a goal: the nearest enemy city or army. If that army is clearly
	# stronger, gather with the nearest friendly army instead.
	var goal := Vector2i.MAX
	var goal_d := 1 << 30
	var goal_army: Army = null
	for t in s.all_cities():
		if t.owner == army.owner:
			continue
		var d := Hex.distance(army.coord, t.coord)
		if d < goal_d:
			goal_d = d
			goal = t.coord
			goal_army = s.army_at(t.coord)
	for e in s.armies.values():
		if e.owner == army.owner:
			continue
		var d := Hex.distance(army.coord, e.coord)
		if d < goal_d:
			goal_d = d
			goal = e.coord
			goal_army = e
	if goal == Vector2i.MAX:
		return {}
	var allow_merge := false
	if goal_army != null and goal_army.owner != army.owner \
			and goal_army.strength() > army.strength() * 1.25:
		var friend := _nearest_friend(s, army)
		if friend != null:
			goal = friend.coord
			allow_merge = true
		elif goal_d <= 2:
			return {}  # Hold position rather than walk into a stronger army.
	var best := army.coord
	var best_score := Hex.distance(army.coord, goal) * 10.0
	for c in reach:
		var kind: String = reach[c].kind
		if kind != "move" and not (allow_merge and kind == "merge"):
			continue
		var score: float = Hex.distance(c, goal) * 10.0 + reach[c].cost * 0.1
		if score < best_score:
			best_score = score
			best = c
	if best == army.coord:
		return {}
	return s.move_army(army.id, best)


static func _nearest_friend(s: CampaignState, army: Army) -> Army:
	var best: Army = null
	var best_d := 1 << 30
	for a in s.armies_of(army.owner):
		if a == army or a.units.size() + army.units.size() > CampaignState.MAX_ARMY_UNITS:
			continue
		var d := Hex.distance(a.coord, army.coord)
		if d < best_d:
			best_d = d
			best = a
	return best
