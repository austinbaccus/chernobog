# Chernobog

A grand-strategy / real-time-strategy hybrid built in Godot 4.7. See
[design.md](design.md) for the design. The Godot project lives in
[`chernobog/`](chernobog/).

![Campaign map](docs/screenshots/campaign.png)
![Battle](docs/screenshots/battle.png)

## v0.1 — what's in

**Campaign (turn-based, hex map)**
- Random hex map (26×18) with water, grassland, forest, mountain and desert, drawn in grayscale.
- You vs 1–3 CPU nations. Each starts with a capital (city + factory) and an army.
- Cities (always have a road), roads, factories and banks. Roads cut movement cost when both tiles have one.
- Income every turn: 50 per city, +100 per bank.
- Armies move with movement points (slowest unit decides), merge when moved onto a friendly army (max 20 units), claim tiles and capture cities.
- Recruit infantry, tanks and artillery in a city with a factory.
- Moving onto an enemy army starts a battle: fight it in 3D or auto-resolve. The winner takes the tile, the loser's army is destroyed, and units that died are gone for good.
- CPU nations build, recruit, expand and attack (including you). Last nation standing wins.

**Battles (real-time 3D)**
- Units are little cubes: infantry squads (4 members that disappear as the squad takes damage), tanks (cannon + machine gun, so units carry several weapons), artillery (indirect fire, arcs over obstacles, splash damage, can fire at a ground location).
- Trees, rocks, dunes and city buildings depend on the tile. Tall obstacles block line of sight and pathing.
- Fortifications: infantry can build up to 4 walls per battle. Units behind a wall take 60% less direct-fire damage. CPU defenders dig in.
- Select (click / drag box / Ctrl+A), move, attack, attack-move, fire at ground, halt. CPU side attacks.

**Quality of life**: ultrawide (the view expands horizontally), unlimited framerate (VSync toggle and FPS cap in the main menu), F11 fullscreen, F3 FPS counter.

**Not in v0.1**: LAN multiplayer, saving/loading, unit upgrades/equipment, splitting armies, battles with more than two armies, sound.

## Controls

| | Campaign | Battle |
|---|---|---|
| Camera | WASD / arrows pan, wheel zoom | WASD / arrows pan, wheel zoom, Q/E or middle-drag rotate |
| Select | Left-click tile/army | Left-click, drag a box, Shift adds, Ctrl+A all |
| Orders | Right-click a highlighted tile to move; dark tiles attack | Right-click ground to move, right-click enemy to attack |
| Other | Space/Enter end turn, Esc deselect | F attack-move, G fire at ground (artillery), B build wall, H halt, Esc cancel |

## Running

Open `chernobog/project.godot` in Godot 4.7, or:

```bash
/Applications/Godot.app/Contents/MacOS/Godot --path chernobog
```

## Tests

Headless test suite (rules, AI, battle simulation, simulated mouse input, campaign ↔ battle flow):

```bash
/Applications/Godot.app/Contents/MacOS/Godot --headless --path chernobog --script res://tests/run_tests.gd
```

Pass a filter after `--` to run a subset, e.g. `-- test_battle`. Exit code is non-zero on failure.

Screenshots and a benchmark (opens a window briefly):

```bash
/Applications/Godot.app/Contents/MacOS/Godot --path chernobog --resolution 1280x720 -- --demo=campaign_select --screenshot=/tmp/campaign.png
```

Demos: `campaign`, `campaign_select`, `battle`, `battle_action`, `bench` (40-unit forest battle with VSync off, prints average FPS).
