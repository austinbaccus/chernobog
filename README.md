# Chernobog

Multiplayer-first RTS in Godot 4.6 with C#. Ground rules are in [docs/foundations.md](docs/foundations.md).

## Playing together

One player hosts inside the game (a listen server) and friends join by address. Everyone must run the same version; the main menu shows it, and a mismatched client is turned away with a message.

**Host**
1. Main menu: type your name, then **Host game**.
2. The lobby tries to open UDP port 7777 on your router with UPnP. It closes the port again when you leave or quit, and the mapping expires after 4 hours in case the game crashes.
3. Give friends an address from the lobby (it has a Copy button):
   - **Internet**: shown once the router port is open.
   - **Same network**: friends on your Wi-Fi.
   - **Tailscale**: friends on your tailnet.
4. Press **Start game** when everyone is in the list.

The first time you host, Windows Firewall (or macOS) asks whether to allow the game on the network. Allow it.

If the lobby says no UPnP router was found, either forward UDP 7777 to your PC in your router's settings and give friends your public IP, or have everyone use Tailscale.

**Friend**
Type the host's address (optionally `address:port`) and press **Join game**. You can join at any time, also after the host has started the game: you go straight into it and appear on the bridge. Someone who drops out can rejoin the same way.

## In the game

Everyone spawns in first person as a capsule on the bridge of a 49 m ship (ShipV3), in the middle of a field of spinning asteroid cubes. Behind the bridge a corridor runs past six side rooms to the engine room, and a ladder in the corridor leads to a crawl deck below.One player at a time can fly the ship from the helm at the front of the bridge, looking out of its forward windows; everyone else is free to walk around inside. A reactor stands in the middle of the engine room, glowing, pulsing and humming.

The ship is heavy. It takes several seconds to reach its top speed of 25 m/s (62 with boost) and as long to lose it, and it swings its nose slowly: the mouse says how far to turn and the ship gets there at its own pace. The four thruster pods swivel on their mounts to push the way the helm is steering.

Besides the helm there are nine more stations, each manned by one player at a time with F (F leaves again):

| Station | Where | What it does |
| --- | --- | --- |
| Weapons | Bridge, right of the helm | Click launches a torpedo straight ahead (one a second). It explodes when it touches an asteroid, or after 10 seconds |
| Drone | Forward port side room | Click launches the drone and puts you in control of it, looking through its camera. F hands control back; the drone stays where it is. Click again to fly it again, R to recall it |
| Radar | Middle port side room | The console's screen shows everything within 600 m as dots, the ship's nose toward the top: asteroids green, the drone blue, torpedoes red. Manning it brings the picture up large |

| Captain's chair | Bridge, behind the helm | The computer in front of the chair shows the ship's speed, heat and reactor output. L switches the emergency lighting: the white lamps inside go dim red |
| Fuel mix (four) | One screen at each thruster: the front two on the bridge's side walls, where the thruster mounts show; the rear two at the ends of the engine room's side recesses | The screen shows that thruster's mix of matter and antimatter. A gives more matter, D more antimatter, 5 % a press. It changes nothing about how the ship flies yet |
| Reactor | Engine room, in front of the reactor | The console shows the reactor's output (0 to 100 MJ), the heat and the thrust. W raises the output 5 MJ, S lowers it. Thrust follows output (50 MJ is normal thrust, 100 MJ double, 0 none) and the heat climbs with it, steeply near the top. The reactor glows brighter and hums higher the more it puts out |

The ship carries 12 torpedoes; the weapons station shows how many are left.Six enemy ships (blue capsules) wander slowly about the map; a torpedo that touches one destroys it, and they show on the radar in amber. An enemy sees the ship only when it is within 100 m, within 15 degrees of straight ahead of the enemy's nose, and no asteroid is on the line between them. While it sees the ship (and for 3 seconds after) it is red, and it fires a torpedo at the ship every 2.5 seconds. Enemy torpedoes go off against the hull but do no damage yet. Heat is only shown for now: nothing happens when it gets high. At the helm, L switches the headlights on the nose on and off.

| | Walking | At the helm | Flying the drone |
| --- | --- | --- | --- |
| Move | WASD, Shift to run, Space to jump | W/S forward/back, A/D strafe, Space/Ctrl up/down, Shift boost | The same as the helm |
| Mouse | Look | Steer (pitch and yaw) | Look; the drone flies where you look |
| Other | F near a station mans it; F at a ladder climbs it (look up or down to choose) | Q/E roll, L headlights, F leaves the helm | F returns to the station |

Esc opens a menu (Resume, Options, Leave game) and frees the mouse; click to capture it again. F3 opens a debug menu for fast tuning: the ship's top speed, boost and turn rate, plus the frame rate. Anyone can move a slider; the host applies the change for everyone. The ladder moves you a level at a time for now rather than being climbed.Doors slide open as you walk up to them, with a hiss; they are looks only and don't block you. The ship has no ceiling yet. The debug menu also has a brightness slider (0.2 to 3 times), which changes only your own picture. Options, here and on the title screen, has a fullscreen/windowed switch; the choice is remembered.

How it's networked: the host runs the real simulation of every body and the ship. Each client sends its controls every physics tick (repeating the last few, so a lost packet loses nothing) and moves its own body right away (prediction), then corrects to the host's snapshot, which comes back every tick. A client at the helm flies its own copy of the ship the same way. Everything else a client sees (the ship, when someone else flies, and other players) is replayed from the host's snapshots a little behind (100 ms, more when packets have been arriving unevenly), so there is always a snapshot either side of the moment on screen. The replay clock catches up by running up to 5% fast or slow, never by jumping, so motion stays even. Bodies walk on a still copy of the ship's interior in a physics world of their own, so the ship's flying never disturbs walking, and are drawn on the real ship, so it carries riders with it. The asteroid field is built on every machine from one seed the host sends.

## Builds

Every push to `main` exports Windows, Linux and macOS builds (`.github/workflows/build.yml`) and publishes them as a GitHub Release tagged `build-<n>`. Other branches and pull requests don't build. To start one by hand, use **Run workflow** on the Actions tab. The last 10 builds are kept.

To export locally, use Project > Export in the editor; output goes to `build/`, which git ignores. When you upgrade Godot, change `GODOT_VERSION` in the workflow to match `Chernobog.csproj`.

The macOS build is unsigned: the first time, right-click the app and choose **Open**.

## Code layout

| Path | What it does |
| --- | --- |
| `scripts/Net/Network.cs` | Autoload `Network`: host/join over ENet, lobby player list, version check, start game |
| `scripts/Net/PortMapper.cs` | Opens and closes the router port with UPnP, off the main thread |
| `scripts/Net/AutoTest.cs` | Scripted multiplayer test (see below) |
| `scripts/UI/` | Main menu and lobby, built in code |
| `scripts/Gameplay/World.cs` | The game map: input, host simulation, snapshots, HUD |
| `scripts/Gameplay/Ship.cs` | The ship: loads the model, its stations, ladders, spawn points and flight; doors, thruster pods and the reactor |
| `scripts/Gameplay/Drone.cs`, `Torpedo.cs`, `Enemy.cs` | The drone, the torpedoes (and their explosions) and the enemy ships, all moved by the host |
| `scripts/UI/RadarScreen.cs`, `StatusScreen.cs` | The radar picture, and the captain's and reactor station's screens |
| `assets/audio/` | Placeholder sounds: thruster loops made by `tools/make_thruster_audio.py`,the reactor hum, explosion, torpedo launch and door hiss by `tools/make_effect_audio.py`. Swap in real recordings with the same names (keep Loop Mode on Forward in the import settings of the loops) |
| `scripts/Gameplay/ThrusterAudio.cs` | Engine rumble and boost hiss, driven by the ship's thrust |
| `assets/models/shipv3/shipv3.glb` | The ship model the game loads, exported from Blender |
| `assets/blender/` | `typhoon.blend`, plus `export_shipv3.py` (writes `shipv3.glb` from the ShipV3 collection); run it inside Blender. `build_ship.py` and `export_ship.py` belong to the earlier 175 m ship (`assets/models/ship/ship.glb`), which the game no longer loads |
| `scripts/Gameplay/PlayerCharacter.cs` | First-person body, prediction and correction |
| `scripts/Gameplay/AsteroidField.cs` | Seeded field of spinning cubes |

## Testing multiplayer from the command line

Run three copies on one machine (host, a client, and a client with the wrong version):

```bash
godot --headless --path . -- --autotest=host --expect=2 &
godot --headless --path . -- --autotest=reject --fake-version=0.0.0 &
godot --headless --path . -- --autotest=join
```

Each prints `AUTOTEST <role> PASS` or `FAIL` and exits 0 or 1. The client walks to the helm, takes it and flies the ship in a zigzag, so its course keeps changing; it passes once the ship has moved 200 m. The host passes when a client is flying, the ship has moved 200 m, and the host's own body is still standing on the bridge. Both print the asteroid field's checksum, which must match. With `--expect=3` and a second `join`, whichever client doesn't get the helm passes by riding along.

To test joining a game in progress, start a third client with `--autotest=join --expect=3 --late` after the game has begun (give the host and first client `--stay`); it passes after riding along on the deck for 8 seconds in a slot of its own. Add `--tune` to the client to have it set the ship's top speed to 150 m/s from the debug menu first; it fails unless the ship then goes faster than the default top speed.Add `--ladder` to both to have the client climb down the corridor ladder and walk along the crawl deck instead.`--torpedo` has it man the weapons station and launch a torpedo, and both sides check they saw it explode and that 11 are left (add `--enemy` to have the host park an enemy ship dead ahead first, which the torpedo must destroy); `--engineer` has it turn the reactor up at the reactor station, and both check output, thrust and heat rose;`--captain` has it sit in the captain's chair and switch on the emergency lighting; `--mix` (or `--mix-rear`) has it set a thruster's fuel mix at the front port (rear port) screen; `--hunted` has the host park an enemy ship ahead with its nose at the ship, and both check it turns red and its torpedo goes off against the hull; `--drone` has it launch the drone, fly it 45 m from the ship and hand control back; `--radar` has it man the radar station and check the picture came up with rocks on it; `--reactor` has it walk aft to the reactor and check that the reactor stops it and pulses. Add `--outside` to either side to look at the ship from a camera off its port quarter, for screenshots of the hull. Add `--host-flies` to both to have the host fly while the client walks laps of the bridge, and `--maneuver` to have the pilot keep changing thrust direction and turning for 12 seconds instead of flying 200 m. The joining client also prints how smoothly the ship moved on its screen (`on-screen accel` and `jolts`, frames where the ship seems to accelerate faster than it can, which is rubberbanding; and `ship speed wobble`, how far each frame's on-screen step strays from the ship's velocity, where under 1% looks smooth), how often the host corrected it, and how many frames it had to guess past the newest snapshot. Run it without `--headless` too: real windows pace frames unevenly, which headless runs don't show.

To test with lag, run `python3 tools/lagproxy.py 40 10 0.01` (40 ms each way, ±10 ms jitter, 1% loss) and have the client use `--address=127.0.0.1:7778`, or join `127.0.0.1:7778` from the menu. Two more numbers add an outage, dropping every packet both ways for a while: `python3 tools/lagproxy.py 40 10 0.02 4 14` cuts the link 4 s after the client connects, for 14 s. `--maneuver=30` makes the maneuver last 30 s instead of 12, so the test outlasts the outage. A client fails if its session ends early, so a dropped connection shows up as a `FAIL` with the reason.

### Network log

Every copy of the game writes lines starting with `NET` to `godot.log` (on Windows, `%APPDATA%\Godot\app_userdata\Chernobog\logs\`; the last 5 launches are kept, the newest is `godot.log`). They record joins, each peer's ping, packet loss and longest gap every 15 s, any second of silence from a peer and when it comes back, frames slower than 0.25 s, and why each connection ended: the other side quit, left, was turned away, or timed out after so many seconds of silence. ENet gives up on a silent peer after 15 to 30 s. `reject` passes when the host turns it away. Add `--screenshot=/abs/path.png --shot-at=5` (without `--headless`) to save a screenshot, and `--stay` to keep a process running after its check.
