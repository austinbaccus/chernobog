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

Everyone spawns in first person as a capsule on the bridge of a 49 m ship (ShipV3), in the middle of a field of spinning asteroid cubes. Behind the bridge a corridor runs past six side rooms to the engine room, and a ladder in the corridor leads to a crawl deck below. One player at a time can fly the ship from the helm at the front of the bridge, looking out of its forward windows; everyone else is free to walk around inside.

| | Walking | At the helm |
| --- | --- | --- |
| Move | WASD, Shift to run, Space to jump | W/S forward/back, A/D strafe, Space/Ctrl up/down, Shift boost |
| Mouse | Look | Steer (pitch and yaw) |
| Other | F near the helm takes it; F at a ladder climbs it (look up or down to choose) | Q/E roll, F leaves the helm |

Esc opens a menu (Resume, Leave game) and frees the mouse; click to capture it again. F3 opens a debug menu for fast tuning: the ship's top speed, boost and turn rate, plus the frame rate. Anyone can move a slider; the host applies the change for everyone. The ladder moves you a level at a time for now rather than being climbed. Doors slide open as you walk up to them; they are looks only and don't block you. The ship has no ceiling yet.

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
| `scripts/Gameplay/Ship.cs` | The ship: loads the model, its helm, ladders, spawn points and flight |
| `assets/audio/` | Placeholder thruster loops, made by `tools/make_thruster_audio.py`; swap in real recordings with the same names (keep Loop Mode on Forward in the import settings) |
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

To test joining a game in progress, start a third client with `--autotest=join --expect=3 --late` after the game has begun (give the host and first client `--stay`); it passes after riding along on the deck for 8 seconds in a slot of its own. Add `--tune` to the client to have it set the ship's top speed to 150 m/s from the debug menu first; it fails unless the ship then goes faster than the default top speed. Add `--ladder` to both to have the client climb down the corridor ladder and walk along the crawl deck instead. Add `--host-flies` to both to have the host fly while the client walks laps of the bridge, and `--maneuver` to have the pilot keep changing thrust direction and turning for 12 seconds instead of flying 200 m. The joining client also prints how smoothly the ship moved on its screen (`on-screen accel` and `jolts`, frames where the ship seems to accelerate faster than it can, which is rubberbanding; and `ship speed wobble`, how far each frame's on-screen step strays from the ship's velocity, where under 1% looks smooth), how often the host corrected it, and how many frames it had to guess past the newest snapshot. Run it without `--headless` too: real windows pace frames unevenly, which headless runs don't show.

To test with lag, run `python3 tools/lagproxy.py 40 10 0.01` (40 ms each way, ±10 ms jitter, 1% loss) and have the client use `--address=127.0.0.1:7778`, or join `127.0.0.1:7778` from the menu. Two more numbers add an outage, dropping every packet both ways for a while: `python3 tools/lagproxy.py 40 10 0.02 4 14` cuts the link 4 s after the client connects, for 14 s. `--maneuver=30` makes the maneuver last 30 s instead of 12, so the test outlasts the outage. A client fails if its session ends early, so a dropped connection shows up as a `FAIL` with the reason.

### Network log

Every copy of the game writes lines starting with `NET` to `godot.log` (on Windows, `%APPDATA%\Godot\app_userdata\Chernobog\logs\`; the last 5 launches are kept, the newest is `godot.log`). They record joins, each peer's ping, packet loss and longest gap every 15 s, any second of silence from a peer and when it comes back, frames slower than 0.25 s, and why each connection ended: the other side quit, left, was turned away, or timed out after so many seconds of silence. ENet gives up on a silent peer after 15 to 30 s. `reject` passes when the host turns it away. Add `--screenshot=/abs/path.png --shot-at=5` (without `--headless`) to save a screenshot, and `--stay` to keep a process running after its check.
