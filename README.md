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
Type the host's address (optionally `address:port`) and press **Join game**.

The game currently loads a test map: each player gets a cube and right-clicks to move it. The host moves every cube and syncs positions to everyone; clients only send requests. Esc leaves.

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
| `scripts/Sandbox/` | Multiplayer test map |

## Testing multiplayer from the command line

Run three copies on one machine (host, a client, and a client with the wrong version):

```bash
godot --headless --path . -- --autotest=host --expect=2 &
godot --headless --path . -- --autotest=reject --fake-version=0.0.0 &
godot --headless --path . -- --autotest=join
```

Each prints `AUTOTEST <role> PASS` or `FAIL` and exits 0 or 1. The host passes once the client's cube has moved to the client's target. The client passes once it sees that position synced back. `reject` passes when the host turns it away. Add `--screenshot=/abs/path.png --shot-at=5` (without `--headless`) to save a screenshot, and `--stay` to keep a process running after its check.
