# Chernobog
A grand-strategy/real-time strategy hybrid game where you build, equip, and command a modern day army to win a war against your opponents.

The game operates on two levels: grand strategy `campaigns`, and real-time strategy `battles`. A `campaign` consists of turn-based gameplay and smaller `battles`. `Campaigns` are fought on a large map of hexagons. When two armies meet, a smaller RTS `battle` ensues on that particular hexagon. 

Engine: Godot
Platforms: Windows, Mac (ARM, Metal), Linux
Target performance: Stable 60 FPS on an M1 macbook
Modes: Singleplayer against CPUs, Multiplayer (LAN-only for now)

Quality of Life features:
- Ultrawide support
- Unlimited framerate support

# Theme
For now, leave everything uncolored and untextured. Minimalist white and grayscale. 

# Campaigns
It's Total War, but with hexagon tiles.

## Tiles
Tiles are hexagon shaped pieces of territory on the main map. They have a few properties:
- terrain type (water, grassland, forest, mountain, desert)
- contains armies (armies can be moved onto tiles)
- tile improvements
  - `city`
  - `road`

## Cities
Cities are tile improvements. Cities can be upgraded to contain infrastructure.

## Infrastructure
Buildable upgrades for `cities` and tiles. 

City infrastructure:
- `Factories` (builds units for armies)
- `Bank` (produces wealth for the occupying player)

Cities automatically come with a `Road` improvement

Regular tile infrastructure:
- `Road` (decreases army movement cost to traverse that tile, as long the tile that army is moving from also has a road)

## Armies
Armies are made up of multiple units. Army mechanics work like Total War unless otherwise specified. They have a certain range of tiles they can traverse each turn. 

For the first version, let's keep it simple and not include things like bonuses, generals, xp, upkeep cost, etc. It should simply be a collection of units that can move around the map together. Armies can also recruit new units if they're in a city with a factory.

# Battles
These are 3D RTS engagements between 2 or more armies that take place inside of a campaign hexagon tile. Typically, the goal is to wipe out the opposing army. Armies can build fortifications on the map during the battle. The winner of the battle will take control of that tile. For now, land battles only. 

## Units

For the first version, units are little cubes that can move and attack other units. Plan for an individual unit to potentially be made of multiple objects, like a squad of infantry.

Units have speed, health, attack damage, attack accuracy, and attack range. Plan on implementing an upgrade system later where units can be equipped with different weapons and equipment that modifies these stats. Plan for a single unit being able to have multiple types of weapons.

Most units can only attack another unit with direct line-of-sight. But some, like artillery, would be able to fire in an arc to either attack a specific target or a specific location.

Units persist across battles in a campaign. If a unit is destroyed in a battle, it won't be available after the battle in the campaign map. For right now, this isn't important because things like unit experience, damage, ammo, health, etc, won't be tracked. Those features may come later.
