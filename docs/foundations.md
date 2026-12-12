# Chernobog foundations

Last updated: 2026-12-12

Chernobog is a multiplayer-first RTS built in Godot 4.6 with C#. This file records the ground rules the project is built on. Each section states a decision and what it means for day-to-day work, and it changes when a decision changes.

## Platform compatibility

Chernobog supports Windows, Linux and macOS as first-class platforms. A feature is not done until it works on all three, and no platform gets a build the others lack.

| Platform | Architecture | Renderer | Export | Notes |
| --- | --- | --- | --- | --- |
| Windows | x86_64 | Vulkan (Forward+) | .exe + .pck | Primary dev machine |
| Linux | x86_64 | Vulkan (Forward+) | binary + .pck | Native build, not Proton |
| macOS | Universal (arm64 + x86_64) | Metal (Forward+) | .app in a .zip | Performance target: stable 60 FPS on an M1 MacBook |

### How builds are made

1. All three exports come from Godot 4's export templates, run from one machine or CI. No Mac is needed to build the macOS export.
2. A GitHub Action exports all three platforms when a version tag is pushed.
3. The Action publishes the builds to a public chernobog-builds repo, so players can download without access to the source repo.
4. The game checks for a newer .pck at launch and updates itself.

### macOS signing

macOS builds are unsigned for now. Each player bypasses Gatekeeper once, either with right-click > Open or by running `xattr -dr com.apple.quarantine Chernobog.app`. A $99/year Apple Developer account would let us sign and notarize builds, and is optional until the game reaches people outside the friends group.

### Rules for portable code

- No OS-specific APIs, plugins or GDExtensions unless they ship binaries for all three platforms.
- Paths are case-correct: Linux and some macOS volumes are case-sensitive, so `res://Units/Tank.tscn` and `res://units/tank.tscn` are different files.
- Use `res://` and `user://` paths and forward slashes, never drive letters or backslashes.
- Stay on renderer features that work on both Vulkan and Metal; check new shaders on macOS.
- Test each release on all three platforms before tagging it.
- C# builds through .NET, which Godot exports for all three desktop platforms. NuGet packages with native code must ship Windows, Linux and macOS binaries.
- Native libraries in the multiplayer stack (ENet is built in; GodotSteam later) must have builds for all three.

### Open questions

- Who tests on Linux and macOS before each tag, and on what hardware?
- Do we add a Linux ARM64 export later (for example, for a Steam Deck successor or Raspberry Pi)?
