using System.Collections.Generic;
using System.Linq;
using Chernobog.Net;
using Chernobog.UI;
using Godot;

namespace Chernobog.Gameplay;

/// <summary>
/// The game map: one ship, one asteroid field, and a first-person body per
/// player walking around inside the ship.
///
/// Networking (the host is the authority on everything):
///  - Every physics tick each client sends its input to the host. The host
///    simulates every body and the ship, and sends a snapshot back each tick.
///  - A client moves its own body at once from its own input (prediction)
///    and corrects it from the snapshots; everything else it shows is the
///    host's snapshot, smoothed.
///  - The asteroid field is built from a seed the host sends once.
///  - One player at a time can man each station: the helm flies the ship,
///    weapons launches torpedoes, the drone station launches and flies the
///    drone, radar shows what is around.
///  - F uses what you stand next to: a station (man it or leave it), or a
///    ladder (the host moves you to the ladder's next level). A click (or R)
///    at a station asks the host to do what the station does.
///  - The host flies the drone, the torpedoes and the enemy ships and puts
///    them in the snapshots, like the ship, along with the reactor's output,
///    the heat, the torpedoes left and whether the headlights are on.
/// </summary>
public partial class World : Node3D
{
	public const float MouseSensitivity = 0.0025f;
	public const float PilotMouseSensitivity = 0.0015f;
	private static readonly Color[] Tints =
	{
		new(0.95f, 0.35f, 0.3f), new(0.3f, 0.6f, 0.95f), new(0.4f, 0.85f, 0.4f), new(0.95f, 0.8f, 0.3f),
		new(0.75f, 0.45f, 0.9f), new(0.3f, 0.85f, 0.85f), new(0.95f, 0.55f, 0.75f), new(0.85f, 0.85f, 0.85f),
	};

	private Ship _ship;
	private SubViewport _deckSpace;
	private AsteroidField _field;
	private readonly Dictionary<long, PlayerCharacter> _characters = new();
	private readonly HashSet<long> _readyPeers = new();
	// Who mans each station (Ship.Helm, Ship.Weapons, ...), 0 for nobody. The
	// host decides; its snapshots tell everyone.
	private readonly long[] _crew = new long[Ship.StationCount];
	private long _pilotId { get => _crew[Ship.Helm]; set => _crew[Ship.Helm] = value; }
	private int _lastSeat = -1;
	private int _seq;
	private float _lookYaw, _lookPitch;
	private Vector2 _mouseTurn;
	private bool _captured;
	private double _pilotQuiet;
	private PlayerInput _pilotInput;
	// At the helm: how far the mouse has asked the ship to turn that it hasn't
	// turned yet. The ship works this off at its own pace.
	private Vector2 _turnOwed;
	public const float MaxTurnOwed = 0.8f; // radians

	// The drone (one at a time) and the torpedoes in flight. The host flies
	// them; clients draw them from the snapshots.
	private Drone _drone;
	private bool _droneFlown;             // the drone station's operator is flying it
	private PlayerInput _droneInput;      // host: the operator's latest input
	private float _droneYaw, _dronePitch; // operator: where we point the drone
	private bool _wasDroning, _droneView;
	private readonly Dictionary<int, Torpedo> _torpedoes = new();
	private int _nextTorpedo, _torpedoReadyTick;
	public const float TorpedoReload = 1f; // seconds between launches
	public const int MaxTorpedoes = 12;
	// Client: explosions the host has told us of, waiting for the replay to reach them.
	private readonly List<(int Tick, Vector3 At)> _booms = new();
	private RadarScreen _radarHud;

	// The ship's state that the stations show and change. The host keeps it;
	// its snapshots tell everyone.
	public const int TorpedoStock = 12;
	public const float MaxOutput = 100f;   // megajoules
	public const float NormalOutput = 50f; // the output the ship's normal thrust is tuned for
	public const float OutputStep = 5f;
	private int _torpedoesLeft = TorpedoStock;
	private float _output = NormalOutput;
	private float _heat = HeatAt(NormalOutput);
	private bool _lightsOn;
	private bool _emergency;
	// Each thruster's fuel mix: the percent of it that is antimatter. Nothing flies by it yet.
	private readonly float[] _mix = { 50f, 50f, 50f, 50f };
	public const float MixStep = 5f;
	private Godot.Environment _env;
	private const float Ambient = 0.45f, EmergencyAmbient = 0.1f;

	/// <summary>The heat (percent) the ship settles at with the reactor at this output: it climbs steeply near the top.</summary>
	public static float HeatAt(float output) => 15f + 85f * Mathf.Pow(output / MaxOutput, 2f);
	/// <summary>Seconds for the heat to get about two thirds of the way to where it is going.</summary>
	public const float HeatSeconds = 12f;

	// Enemy ships. The host moves them; clients draw them from the snapshots.
	public const int EnemyStart = 6;
	private readonly Dictionary<int, Enemy> _enemies = new();
	private readonly RandomNumberGenerator _rng = new();

	// Host: the tick counter stamped on snapshots, and the pilot's inputs
	// waiting to be flown, one per tick, with a little buffer so uneven
	// packet arrival doesn't make the ship's motion uneven.
	private int _tick;
	private readonly Queue<PlayerInput> _pilotQueue = new();
	private bool _pilotPrimed;
	private int _pilotAck;

	// Client: recent snapshots, replayed a little behind the newest so there
	// is always one before and one after the moment being drawn. The delay is
	// InterpTicks plus however unevenly snapshots have been arriving lately.
	public const int InterpTicks = 6;
	public const int MaxInterpTicks = 20;
	/// <summary>Seconds of snapshot arrival times kept to judge lag and unevenness.</summary>
	private const double ArrivalWindow = 3.0;
	/// <summary>The most the replay clock may run fast or slow while catching up (0.05 = 5%).</summary>
	private const double MaxClockSlew = 0.05;
	/// <summary>Pilot inputs the host holds in hand before flying them, to ride out uneven arrival.</summary>
	public const int PilotBuffer = 3;
	private struct Snap
	{
		public int Tick;
		public Vector3 ShipPos, ShipVel, ShipTurn;
		public Quaternion ShipRot;
		public double FieldTime;
		public Dictionary<long, (Vector3 Pos, float Yaw, float Pitch)> Bodies;
		public bool DroneOut;
		public Vector3 DronePos, DroneVel;
		public float DroneYaw, DronePitch;
		public Dictionary<int, (Vector3 Pos, Vector3 Vel)> Torpedoes;
		public Dictionary<int, (Vector3 Pos, Vector3 Vel, bool Alert)> Enemies;
	}
	private readonly List<Snap> _snaps = new();
	private double _clock;
	private double _tickOffset;      // replay tick = clock * tick rate + this, eased toward the target
	private double _targetOffset;
	private bool _clockSynced;
	private readonly Queue<(double Clock, double Sample)> _arrivals = new();
	/// <summary>Client: how far behind the newest snapshot the replay runs, in ticks.</summary>
	public double InterpDelay { get; private set; } = InterpTicks;
	// Client at the helm: the ship it predicted after each of its inputs.
	private readonly List<(int Seq, Vector3 Pos, Quaternion Rot, Vector3 Vel, Vector3 Turn)> _shipHistory = new();
	private readonly List<PlayerInput> _recentInputs = new();
	// Client at the helm: the field time the host will fly our latest input at.
	private double _pilotFieldTime;
	/// <summary>Client at the helm: how often the host's answer moved our ship.</summary>
	public int ShipCorrections { get; private set; }
	/// <summary>Client: frames drawn past the newest snapshot (guessing ahead).</summary>
	public int ExtrapolatedFrames { get; private set; }

	private Label _status, _prompt, _controls;
	private Control _pauseMenu;
	private DebugMenu _debug;

	public Ship Ship => _ship;
	public AsteroidField Field => _field;
	public long PilotId => _pilotId;
	/// <summary>Who mans a station (Ship.Helm, Ship.Weapons, ...), or 0.</summary>
	public long StationUser(int station) => _crew[station];
	/// <summary>The station a player mans, or -1.</summary>
	public int StationOf(long peerId) => peerId == 0 ? -1 : System.Array.IndexOf(_crew, peerId);
	public Drone Drone => _drone;
	/// <summary>The drone station's operator is flying the drone (rather than sitting at the console).</summary>
	public bool DroneFlown => _droneFlown;
	/// <summary>This player is looking through the drone's camera.</summary>
	public bool DroneView => _droneView;
	public int TorpedoCount => _torpedoes.Count;
	public int TorpedoesLeft => _torpedoesLeft;
	/// <summary>The reactor's output in megajoules, 0 to MaxOutput.</summary>
	public float ReactorOutput => _output;
	/// <summary>The ship's heat, percent.</summary>
	public float Heat => _heat;
	public bool LightsOn => _lightsOn;
	public int EnemyCount => _enemies.Count;
	/// <summary>An enemy ship has seen us (it is red).</summary>
	public bool AnyAlert => _enemies.Values.Any(e => e.Alert);
	/// <summary>Host: enemy torpedoes that went off against our hull so far.</summary>
	public int ShipHits { get; private set; }
	public bool Emergency => _emergency;
	/// <summary>A thruster's fuel mix: the percent that is antimatter (the rest is matter).</summary>
	public float Mix(int thruster) => _mix[thruster];

	/// <summary>
	/// Host, for scripted tests: parks an enemy ship at a place in the world,
	/// its nose at our ship or its tail to us.
	/// </summary>
	public void PlaceEnemy(Vector3 at, bool facingUs = false)
	{
		var us = _ship.SimTransform.Origin;
		foreach (var enemy in _enemies.Values)
		{
			enemy.Place(at, facingUs ? us : at + (at - us), 0f);
			return;
		}
	}
	public int TorpedoesLaunched { get; private set; }
	/// <summary>Explosions shown on this machine so far.</summary>
	public int Explosions { get; private set; }
	private bool Droning => _droneFlown && _drone != null && _crew[Ship.DroneStation] == MyId;
	public int CharacterCount => _characters.Count;
	public PlayerCharacter CharacterOf(long peerId) => _characters.GetValueOrDefault(peerId);
	private long MyId => Multiplayer.GetUniqueId();

	/// <summary>For scripted tests: drive this player without a keyboard.</summary>
	public bool BotControl { get; set; }
	public Vector2 BotMove { get; set; }
	public Vector3 BotThrust { get; set; }
	public Vector3 BotTurn { get; set; }
	/// <summary>For scripted tests: turn this player to look somewhere (BotMove is relative to it).</summary>
	public void BotLook(float yaw, float pitch)
	{
		_lookYaw = yaw;
		_lookPitch = pitch;
	}
	/// <summary>The large radar picture is up (this player mans the radar station).</summary>
	public bool RadarHudVisible => _radarHud.Visible;

	public override void _Ready()
	{
		BuildEnvironment();
		_ship = new Ship { Name = "Ship" };
		AddChild(_ship);
		// Players walk on a copy of the ship's interior in a physics world of its
		// own that never moves. Walking then comes out the same on every machine however
		// the ship is flying (moving the real deck under them made the host and
		// the client disagree whenever the ship turned or changed speed).
		_deckSpace = new SubViewport
		{
			Name = "DeckSpace",
			OwnWorld3D = true,
			Size = new Vector2I(2, 2),
			RenderTargetUpdateMode = SubViewport.UpdateMode.Disabled,
		};
		AddChild(_deckSpace);
		_deckSpace.AddChild(_ship.MakeDeckCopy());
		_field = new AsteroidField { Name = "Field" };
		AddChild(_field);
		BuildHud();
		BuildRadar();

		Network.Instance.PlayersChanged += SyncCharacters;
		Multiplayer.PeerDisconnected += OnPeerDisconnected;
		SyncCharacters();

		if (Multiplayer.IsServer())
		{
			_field.Build((int)GD.Randi());
			_rng.Randomize();
			for (int id = 1; id <= EnemyStart; id++)
			{
				// Not on top of the ship at the start.
				var at = Enemy.RandomPlace(_rng);
				if (at.Length() < 150f)
					at = at.Normalized() * 150f;
				AddEnemy(id).Place(at, Enemy.RandomPlace(_rng), _rng.RandfRange(Enemy.MinSpeed, Enemy.MaxSpeed));
			}
		}
		else
			RpcId(1, MethodName.ClientReady);
		SetCaptured(DisplayServer.GetName() != "headless");
	}

	public override void _ExitTree()
	{
		Network.Instance.PlayersChanged -= SyncCharacters;
		Multiplayer.PeerDisconnected -= OnPeerDisconnected;
		Input.MouseMode = Input.MouseModeEnum.Visible;
	}

	// --- World and HUD ------------------------------------------------------------------

	private void BuildEnvironment()
	{
		var sky = new ShaderMaterial
		{
			Shader = new Shader
			{
				Code = @"shader_type sky;
void sky() {
	vec3 cell = floor(EYEDIR * 280.0);
	float h = fract(sin(dot(cell, vec3(12.9898, 78.233, 37.719))) * 43758.5453);
	float star = step(0.9975, h) * (0.4 + 0.6 * fract(h * 97.0));
	COLOR = vec3(0.008, 0.01, 0.022) + vec3(star);
}",
			},
		};
		_env = new Godot.Environment
		{
			BackgroundMode = Godot.Environment.BGMode.Sky,
			Sky = new Sky { SkyMaterial = sky },
			AmbientLightSource = Godot.Environment.AmbientSource.Color,
			AmbientLightColor = new Color(0.55f, 0.6f, 0.7f),
			AmbientLightEnergy = Ambient,
			TonemapMode = Godot.Environment.ToneMapper.Filmic,
		};
		AddChild(new WorldEnvironment { Environment = _env });
		AddChild(new DirectionalLight3D
		{
			RotationDegrees = new Vector3(-40, -35, 0),
			LightEnergy = 1.3f,
			ShadowEnabled = true,
			DirectionalShadowMaxDistance = 250f,
		});
	}

	private void BuildHud()
	{
		var layer = new CanvasLayer();
		AddChild(layer);
		_status = new Label { Position = new Vector2(14, 10) };
		_status.AddThemeColorOverride("font_outline_color", Colors.Black);
		_status.AddThemeConstantOverride("outline_size", 4);
		layer.AddChild(_status);

		var crosshair = new Label { Text = "+", HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
		crosshair.SetAnchorsPreset(Control.LayoutPreset.Center);
		crosshair.GrowHorizontal = Control.GrowDirection.Both;
		crosshair.GrowVertical = Control.GrowDirection.Both;
		layer.AddChild(crosshair);

		_prompt = new Label { HorizontalAlignment = HorizontalAlignment.Center };
		_prompt.AddThemeFontSizeOverride("font_size", 22);
		_prompt.AddThemeColorOverride("font_outline_color", Colors.Black);
		_prompt.AddThemeConstantOverride("outline_size", 5);
		_prompt.SetAnchorsPreset(Control.LayoutPreset.CenterBottom);
		_prompt.GrowHorizontal = Control.GrowDirection.Both;
		_prompt.GrowVertical = Control.GrowDirection.Begin;
		_prompt.OffsetBottom = -90;
		layer.AddChild(_prompt);

		_controls = new Label { HorizontalAlignment = HorizontalAlignment.Center, Modulate = new Color(1, 1, 1, 0.75f) };
		_controls.AddThemeColorOverride("font_outline_color", Colors.Black);
		_controls.AddThemeConstantOverride("outline_size", 4);
		_controls.SetAnchorsPreset(Control.LayoutPreset.CenterBottom);
		_controls.GrowHorizontal = Control.GrowDirection.Both;
		_controls.GrowVertical = Control.GrowDirection.Begin;
		_controls.OffsetBottom = -20;
		layer.AddChild(_controls);

		_pauseMenu = new CenterContainer { Visible = false };
		_pauseMenu.SetAnchorsPreset(Control.LayoutPreset.FullRect);
		layer.AddChild(_pauseMenu);
		var box = new VBoxContainer { CustomMinimumSize = new Vector2(260, 0) };
		box.AddThemeConstantOverride("separation", 10);
		_pauseMenu.AddChild(box);
		var resume = new Button { Text = "Resume" };
		resume.Pressed += () => SetCaptured(true);
		box.AddChild(resume);
		_pauseBox = box;
		_pauseOptions = Options.BuildMenu(() => ShowPauseOptions(false), darkText: false);
		_pauseMenu.AddChild(_pauseOptions);
		var options = new Button { Name = "Options", Text = "Options" };
		options.Pressed += () => ShowPauseOptions(true);
		box.AddChild(options);
		var leave = new Button { Text = "Leave game" };
		leave.Pressed += () => Network.Instance.EndSession(Multiplayer.IsServer() ? "You stopped hosting." : "");
		box.AddChild(leave);

		// The radar picture, large, for whoever mans the radar station.
		_radarHud = new RadarScreen { Name = "RadarHud", World = this, Visible = false };
		_radarHud.SetAnchorsPreset(Control.LayoutPreset.Center);
		_radarHud.OffsetLeft = -240;
		_radarHud.OffsetRight = 240;
		_radarHud.OffsetTop = -260;
		_radarHud.OffsetBottom = 220;
		layer.AddChild(_radarHud);

		_debug = new DebugMenu { Name = "DebugMenu" };
		layer.AddChild(_debug);
		_debug.Init(_ship);
		_debug.Changed = SetTuning;
		_debug.Brightness = v => _env.TonemapExposure = v;
	}

	/// <summary>The console screens aboard: radar, the captain's computer and the reactor station.</summary>
	private void BuildRadar()
	{
		AddScreen("Radar", new RadarScreen { World = this }, Ship.RadarScreenAt, Ship.RadarScreenSize);
		AddScreen("Captain", new StatusScreen { World = this, Shows = StatusScreen.Kind.Captain }, Ship.CaptainScreenAt, Ship.CaptainScreenSize);
		AddScreen("Engineering", new StatusScreen { World = this, Shows = StatusScreen.Kind.Engineering }, Ship.EngineeringScreenAt, Ship.EngineeringScreenSize);
		for (int i = 0; i < Ship.MixScreenAt.Length; i++)
			AddScreen("Mix" + i, new StatusScreen { World = this, Shows = StatusScreen.Kind.Mix, Thruster = i }, Ship.MixScreenAt[i], Ship.MixScreenSize, new Vector2I(640, 280));
	}

	private void AddScreen(string name, Control picture, Transform3D at, float size) =>
		AddScreen(name, picture, at, Vector2.One * size, new Vector2I(384, 384));

	/// <summary>A live screen aboard: the picture is drawn off screen and shown on a flat panel there.</summary>
	private void AddScreen(string name, Control picture, Transform3D at, Vector2 size, Vector2I pixels)
	{
		var view = new SubViewport
		{
			Name = name + "View",
			Size = pixels,
			Disable3D = true,
			RenderTargetUpdateMode = SubViewport.UpdateMode.Always,
		};
		AddChild(view);
		picture.Size = pixels;
		view.AddChild(picture);
		_ship.AddChild(new MeshInstance3D
		{
			Name = name + "Screen",
			Mesh = new QuadMesh { Size = size },
			Transform = at,
			MaterialOverride = new StandardMaterial3D
			{
				ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
				AlbedoTexture = view.GetTexture(),
			},
		});
	}

	private Enemy AddEnemy(int id)
	{
		var enemy = new Enemy { Id = id, Name = "Enemy" + id };
		AddChild(enemy);
		_enemies[id] = enemy;
		return enemy;
	}

	/// <summary>Passes the reactor's output and the headlights on to the ship, which flies, glows and shines by them.</summary>
	private void ApplyShipState()
	{
		_ship.Power = _output / NormalOutput;
		_ship.ReactorDrive = _output / MaxOutput;
		if (_ship.LightsOn != _lightsOn)
			_ship.LightsOn = _lightsOn;
		if (_ship.Emergency != _emergency)
		{
			// With the white lights out the rooms should be dark but for the red lamps.
			_ship.Emergency = _emergency;
			_env.AmbientLightEnergy = _emergency ? EmergencyAmbient : Ambient;
		}
	}

	/// <summary>Everything the radar can see, in ship space (forward is -Z).</summary>
	public void RadarContacts(List<(Vector3 Local, float Size, RadarScreen.Kind Kind)> into)
	{
		var toShip = _ship.GlobalTransform.AffineInverse();
		foreach (var (pos, size) in _field.Rocks)
			into.Add((toShip * pos, size, RadarScreen.Kind.Asteroid));
		foreach (var enemy in _enemies.Values)
			into.Add((toShip * enemy.Position, Enemy.Radius * 2, RadarScreen.Kind.Ship));
		if (_drone != null)
			into.Add((toShip * _drone.Position, 1f, RadarScreen.Kind.Drone));
		foreach (var t in _torpedoes.Values)
			into.Add((toShip * t.Position, 1f, RadarScreen.Kind.Torpedo));
	}

	private VBoxContainer _pauseBox, _pauseOptions;

	private void ShowPauseOptions(bool on)
	{
		_pauseBox.Visible = !on;
		_pauseOptions.Visible = on;
	}

	private void SetCaptured(bool on)
	{
		_captured = on;
		ShowPauseOptions(false);
		_pauseMenu.Visible = !on && DisplayServer.GetName() != "headless";
		Input.MouseMode = on ? Input.MouseModeEnum.Captured : Input.MouseModeEnum.Visible;
	}

	public override void _Notification(int what)
	{
		if (what == NotificationApplicationFocusOut && _captured)
			SetCaptured(false);
	}

	public override void _Process(double delta)
	{
		if (!Multiplayer.IsServer())
		{
			_clock += delta;
			ShowSnapshots(delta);
		}
		_ship.ShowBetweenTicks((float)Engine.GetPhysicsInterpolationFraction(), (float)delta);
		if (Multiplayer.IsServer())
		{
			float between = (float)Engine.GetPhysicsInterpolationFraction();
			_drone?.ShowBetweenTicks(between);
			foreach (var t in _torpedoes.Values)
				t.ShowBetweenTicks(between);
			foreach (var enemy in _enemies.Values)
				enemy.ShowBetweenTicks(between);
		}
		UpdateView();

		var net = Network.Instance;
		string ping = "";
		if (!Multiplayer.IsServer() && Multiplayer.MultiplayerPeer is ENetMultiplayerPeer enet)
		{
			var host = enet.GetPeer(1);
			if (host != null)
				ping = $"   ·   Ping {host.GetStatistic(ENetPacketPeer.PeerStatistic.RoundTripTime):0} ms";
		}
		string pilot = _pilotId == 0 ? "nobody" : net.Players.GetValueOrDefault(_pilotId, "?");
		_status.Text = $"{net.Players.Count} player(s){ping}\nHelm: {pilot}   ·   Speed {_ship.Velocity.Length():0} m/s";
		if (!Multiplayer.IsServer() && _snaps.Count > 0
			&& net.SilenceFrom(1) >= Network.QuietSeconds)
			_status.Text += $"\nConnection to the host interrupted ({net.SilenceFrom(1):0} s)… waiting";

		var me = CharacterOf(MyId);
		int seat = StationOf(MyId);
		bool piloting = seat == Ship.Helm;
		int near = me != null && seat < 0 ? Ship.StationNear(me.Position) : -1;
		_prompt.Text = "";
		if (seat >= 0)
			_prompt.Text = SeatPrompt(seat);
		else if (near == Ship.Helm)
			_prompt.Text = _pilotId == 0 ? "F to take the helm" : $"{pilot} is flying";
		else if (near > Ship.Helm)
			_prompt.Text = _crew[near] == 0
				? $"F to man {Ship.StationNames[near]}"
				: $"{net.Players.GetValueOrDefault(_crew[near], "?")} is at {Ship.StationNames[near]}";
		else if (me != null && Ship.LadderFrom(me.Position, me.Pitch, out _, out bool up, out bool bothWays))
			_prompt.Text = (up ? "F to climb up" : "F to climb down") + (bothWays ? "   ·   look up or down to choose" : "");
		_controls.Text =
			piloting ? "Mouse steer   ·   W/S forward/back   ·   A/D strafe   ·   Space/Ctrl up/down   ·   Q/E roll   ·   Shift boost   ·   L headlights   ·   Esc menu"
			: _droneView ? "Mouse look   ·   W/S forward/back   ·   A/D strafe   ·   Space/Ctrl up/down   ·   Shift boost   ·   Esc menu"
			: seat > Ship.Helm ? "Mouse look   ·   F leave the station   ·   Esc menu"
			: "WASD move   ·   Mouse look   ·   Space jump   ·   Shift run   ·   F use a station or ladder   ·   Esc menu";
		_radarHud.Visible = seat == Ship.Radar;
	}

	private string SeatPrompt(int seat)
	{
		switch (seat)
		{
			case Ship.Helm:
				return $"Flying the ship   ·   L to turn the headlights {(_lightsOn ? "off" : "on")}   ·   F to leave the helm";
			case Ship.Weapons:
				return _torpedoesLeft > 0
					? $"Weapons   ·   Torpedoes {_torpedoesLeft}/{TorpedoStock}   ·   Click to launch   ·   F to leave"
					: $"Weapons   ·   Torpedoes 0/{TorpedoStock}, none left   ·   F to leave";
			case Ship.Captain:
				return $"Captain's chair   ·   L to turn emergency lighting {(_emergency ? "off" : "on")}   ·   F to leave";
			case >= Ship.MixFrontPort:
			{
				float anti = _mix[seat - Ship.MixFrontPort];
				string name = Ship.ThrusterNames[seat - Ship.MixFrontPort];
				return $"{char.ToUpper(name[0])}{name[1..]} thruster   ·   Matter {100f - anti:0} % / antimatter {anti:0} %   ·   A more matter, D more antimatter   ·   F to leave";
			}
			case Ship.Engineering:
				return $"Reactor {_output:0} MJ   ·   Heat {_heat:0} %   ·   W raise, S lower   ·   F to leave";
			case Ship.DroneStation:
				if (_droneFlown)
					return "Flying the drone   ·   F to return to the station";
				return _drone != null
					? "Drone station   ·   Click to fly the drone   ·   R to recall it   ·   F to leave"
					: "Drone station   ·   Click to launch the drone   ·   F to leave";
			default:
				return "Radar   ·   F to leave";
		}
	}

	/// <summary>Looks through the drone's camera while we fly it, and through our own eyes otherwise.</summary>
	private void UpdateView()
	{
		bool view = Droning;
		if (view)
			_drone.SetLook(_droneYaw, _dronePitch); // our own mouse turns the camera at once
		if (view == _droneView)
			return;
		_droneView = view;
		if (view)
			_drone.Camera.Current = true;
		else if (CharacterOf(MyId)?.Camera is { } eyes)
			eyes.Current = true;
		// The ship's engines are a long way off through the drone's link.
		_ship.GetNode<ThrusterAudio>("ThrusterAudio").Gain = view ? -18f : 0f;
	}

	// --- Local input ----------------------------------------------------------------------

	public override void _UnhandledInput(InputEvent e)
	{
		if (e is InputEventKey { Pressed: true, Echo: false } key)
		{
			if (key.Keycode == Key.Escape)
				SetCaptured(!_captured);
			else if (key.Keycode == Key.F3)
				ToggleDebug();
			else if (key.PhysicalKeycode == Key.F && _captured)
				RequestUse();
			else if (key.PhysicalKeycode == Key.L && _captured)
				RequestAct(StationOf(MyId) == Ship.Captain ? ActEmergency : ActLights);
			else if (key.PhysicalKeycode == Key.A && _captured && StationOf(MyId) >= Ship.MixFrontPort)
				RequestAct(ActMixMatter);
			else if (key.PhysicalKeycode == Key.D && _captured && StationOf(MyId) >= Ship.MixFrontPort)
				RequestAct(ActMixAnti);
			else if (key.PhysicalKeycode == Key.R && _captured)
				RequestAct(ActOther);
			else if (key.PhysicalKeycode == Key.W && _captured && StationOf(MyId) == Ship.Engineering)
				RequestAct(ActRaise);
			else if (key.PhysicalKeycode == Key.S && _captured && StationOf(MyId) == Ship.Engineering)
				RequestAct(ActLower);
		}
		else if (e is InputEventMouseButton { Pressed: true } click && DisplayServer.GetName() != "headless")
		{
			if (!_captured)
				SetCaptured(true);
			else if (click.ButtonIndex == MouseButton.Left)
				RequestAct(ActMain);
		}
		else if (e is InputEventMouseMotion motion && _captured)
		{
			if (_pilotId == MyId)
			{
				_mouseTurn += new Vector2(-motion.Relative.Y, -motion.Relative.X) * PilotMouseSensitivity;
			}
			else if (_droneView)
			{
				_droneYaw = Mathf.Wrap(_droneYaw - motion.Relative.X * MouseSensitivity, -Mathf.Pi, Mathf.Pi);
				_dronePitch = Mathf.Clamp(_dronePitch - motion.Relative.Y * MouseSensitivity, -1.5f, 1.5f);
			}
			else
			{
				_lookYaw = Mathf.Wrap(_lookYaw - motion.Relative.X * MouseSensitivity, -Mathf.Pi, Mathf.Pi);
				_lookPitch = Mathf.Clamp(_lookPitch - motion.Relative.Y * MouseSensitivity, -1.5f, 1.5f);
				// Turn the camera now rather than at the next physics tick.
				CharacterOf(MyId)?.SetLook(_lookYaw, _lookPitch);
			}
		}
	}

	/// <summary>Asks the host to change the ship's flight tuning for everyone (the debug menu does this).</summary>
	public void SetTuning(float topSpeed, float boost, float turnRate) => RpcId(1, MethodName.RequestTuning, topSpeed, boost, turnRate);

	/// <summary>F3: shows or hides the debug menu, freeing the mouse to use it.</summary>
	private void ToggleDebug()
	{
		_debug.Visible = !_debug.Visible;
		if (_debug.Visible)
		{
			_debug.Refresh();
			_captured = false;
			_pauseMenu.Visible = false;
			Input.MouseMode = Input.MouseModeEnum.Visible;
		}
		else if (DisplayServer.GetName() != "headless")
		{
			SetCaptured(true);
		}
	}

	/// <summary>Asks the host to use what we stand next to: a station (man it or leave it) or a ladder.</summary>
	public void RequestUse() => RpcId(1, MethodName.Use);

	/// <summary>What a station can be asked to do: the main action (launch a torpedo; launch the drone or take control of it), the other one (recall the drone), the helm's headlights, and the reactor's output up or down a step.</summary>
	public const int ActMain = 0, ActOther = 1, ActLights = 2, ActRaise = 3, ActLower = 4, ActEmergency = 5, ActMixMatter = 6, ActMixAnti = 7;

	/// <summary>Asks the host to do what our station does (one of the Act numbers).</summary>
	public void RequestAct(int what)
	{
		int seat = StationOf(MyId);
		bool fits = what switch
		{
			ActMain => seat == Ship.Weapons || seat == Ship.DroneStation,
			ActOther => seat == Ship.DroneStation,
			ActLights => seat == Ship.Helm,
			ActRaise or ActLower => seat == Ship.Engineering,
			ActEmergency => seat == Ship.Captain,
			_ => seat >= Ship.MixFrontPort,
		};
		if (fits)
			RpcId(1, MethodName.Act, what);
	}

	private static float Key01(Key k) => Input.IsPhysicalKeyPressed(k) ? 1f : 0f;

	private PlayerInput GatherInput()
	{
		int seat = StationOf(MyId);
		bool piloting = seat == Ship.Helm;
		bool droning = Droning;
		bool keys = _captured && !BotControl;
		var move = Vector2.Zero;
		var thrust = Vector3.Zero;
		var turn = Vector3.Zero;
		int flags = 0;
		if (BotControl)
		{
			move = BotMove;
			thrust = BotThrust;
			if (piloting)
				turn = BotTurn;
		}
		else if (keys && piloting)
		{
			thrust = new Vector3(Key01(Key.D) - Key01(Key.A), Key01(Key.Space) - Key01(Key.Ctrl), Key01(Key.S) - Key01(Key.W));
			// The mouse says how far to turn; the ship turns that far at its own
			// pace, so a quick flick of the mouse becomes a slow swing of the nose.
			_turnOwed = (_turnOwed + _mouseTurn).LimitLength(MaxTurnOwed);
			float step = _ship.MaxTurnRate / Engine.PhysicsTicksPerSecond;
			var now = new Vector2(Mathf.Clamp(_turnOwed.X, -step, step), Mathf.Clamp(_turnOwed.Y, -step, step));
			_turnOwed -= now;
			turn = new Vector3(now.X, now.Y, Key01(Key.Q) - Key01(Key.E));
			if (Input.IsPhysicalKeyPressed(Key.Shift))
				flags |= PlayerInput.BoostBit;
		}
		else if (keys && droning)
		{
			thrust = new Vector3(Key01(Key.D) - Key01(Key.A), Key01(Key.Space) - Key01(Key.Ctrl), Key01(Key.S) - Key01(Key.W));
			if (Input.IsPhysicalKeyPressed(Key.Shift))
				flags |= PlayerInput.BoostBit;
		}
		else if (keys && seat < 0)
		{
			move = new Vector2(Key01(Key.D) - Key01(Key.A), Key01(Key.S) - Key01(Key.W));
			if (Input.IsPhysicalKeyPressed(Key.Space))
				flags |= PlayerInput.JumpBit;
			if (Input.IsPhysicalKeyPressed(Key.Shift))
				flags |= PlayerInput.RunBit;
		}
		_mouseTurn = Vector2.Zero;
		if (!piloting)
			_turnOwed = Vector2.Zero;
		if (droning)
			flags |= PlayerInput.DroneBit;
		return PlayerInput.From(++_seq, move, flags, droning ? _droneYaw : _lookYaw, droning ? _dronePitch : _lookPitch, thrust, turn);
	}

	// --- Simulation -------------------------------------------------------------------------

	public override void _PhysicsProcess(double delta)
	{
		float dt = (float)delta;
		int seat = StationOf(MyId);
		if (seat != _lastSeat)
		{
			// Sitting down at a console: face it (the radar's screen is on its top).
			if (seat > Ship.Helm)
			{
				_lookYaw = Ship.StationYaw[seat];
				_lookPitch = Ship.StationPitch[seat];
			}
			_lastSeat = seat;
		}
		if (Droning && !_wasDroning)
		{
			// Taking control: start from the way the drone already points.
			_droneYaw = _drone.Yaw;
			_dronePitch = _drone.Pitch;
		}
		_wasDroning = Droning;
		var input = GatherInput();
		var me = CharacterOf(MyId);

		if (!Multiplayer.IsServer())
		{
			if (me != null)
			{
				if (_pilotId == MyId)
				{
					HoldAtHelm(me);
					me.ClearPrediction();
					// Fly our own copy of the ship now; the host's answer corrects it later.
					// The rocks must be turned as the host will have them when it flies
					// this input, not as replayed (behind), or bumps into them disagree.
					if (_snaps.Count > 0 && _shipHistory.Count > 0)
					{
						_pilotFieldTime = _snaps[^1].FieldTime + _shipHistory.Count * (double)dt;
						_field.ShowTime(_pilotFieldTime);
					}
					_ship.BeginTick();
					_ship.Fly(input, true, dt);
					_ship.EndTick();
					_shipHistory.Add((input.Seq, _ship.Position, _ship.Basis.GetRotationQuaternion(), _ship.Velocity, _ship.TurnRate));
					if (_shipHistory.Count > 240)
						_shipHistory.RemoveAt(0);
				}
				else if (seat > Ship.Helm)
				{
					HoldAtStation(me, seat, input);
					me.ClearPrediction();
				}
				else
				{
					me.Step(input, dt);
					me.RecordPrediction(input.Seq);
				}
			}
			// Send the last few inputs every time, so one lost packet loses nothing.
			_recentInputs.Add(input);
			if (_recentInputs.Count > 5)
				_recentInputs.RemoveAt(0);
			var packed = new Godot.Collections.Array();
			foreach (var r in _recentInputs)
			{
				packed.Add(r.Seq);
				packed.Add(r.Move);
				packed.Add(r.Flags);
				packed.Add(r.Yaw);
				packed.Add(r.Pitch);
				packed.Add(r.Thrust);
				packed.Add(r.Turn);
			}
			RpcId(1, MethodName.SubmitInputs, packed);
			return;
		}

		// Host: apply everyone's input, fly the ship, tell everyone.
		_tick++;
		_ship.BeginTick();
		if (me != null)
			me.Pending.Enqueue(input);
		foreach (var c in _characters.Values)
		{
			while (c.Pending.Count > 0)
			{
				var inp = c.Pending.Dequeue();
				if (inp.Seq <= c.LastAppliedSeq)
					continue;
				c.LastAppliedSeq = inp.Seq;
				int at = StationOf(c.PeerId);
				if (at == Ship.Helm)
				{
					HoldAtHelm(c);
					_pilotQueue.Enqueue(inp);
				}
				else if (at > Ship.Helm)
				{
					HoldAtStation(c, at, inp);
					if (at == Ship.DroneStation && _droneFlown && inp.Drone)
						_droneInput = inp;
				}
				else
				{
					c.Step(inp, dt);
				}
			}
		}
		FlyShip(dt);
		_ship.EndTick();
		FlyDroneAndTorpedoes(dt);
		// The heat drifts toward what the reactor's output makes for.
		_heat = Mathf.Lerp(_heat, HeatAt(_output), 1f - Mathf.Exp(-dt / HeatSeconds));
		ApplyShipState();
		BroadcastSnapshot();
	}

	/// <summary>Host: one tick of the drone and of every torpedo in flight.</summary>
	private void FlyDroneAndTorpedoes(float dt)
	{
		var space = GetWorld3D().DirectSpaceState;
		_drone?.Step(_droneInput, _droneFlown && _droneInput.Drone, dt, space);
		// The enemy ships wander, and any that sees us fires.
		var us = _ship.SimTransform.Origin;
		List<Enemy> firing = null;
		foreach (var enemy in _enemies.Values)
		{
			enemy.Step(dt, _rng);
			if (enemy.Watch(us, space))
				(firing ??= new()).Add(enemy);
		}
		if (firing != null)
		{
			foreach (var enemy in firing)
			{
				// Aimed at where we will be when it gets here.
				var from = enemy.SimPosition + enemy.Facing * (Enemy.Length / 2 + 2f);
				var aim = us + _ship.Velocity * (from.DistanceTo(us) / Torpedo.Speed);
				var torpedo = new Torpedo { Id = -(++_nextTorpedo) };
				torpedo.Name = "EnemyTorpedo" + -torpedo.Id;
				AddChild(torpedo);
				torpedo.Place(from, (aim - from).Normalized() * Torpedo.Speed);
				_torpedoes[torpedo.Id] = torpedo;
			}
		}
		List<int> spent = null;
		foreach (var (id, torpedo) in _torpedoes)
		{
			bool off = torpedo.Step(dt, space, out var at);
			if (torpedo.HitShip)
				ShipHits++;
			// One of ours with an enemy ship on the stretch it just flew: both are gone.
			var from = torpedo.PrevPosition;
			var along = torpedo.SimPosition - from;
			foreach (var enemy in _enemies.Values)
			{
				if (torpedo.Hostile)
					break;
				float t = along.LengthSquared() > 0f ? Mathf.Clamp((enemy.SimPosition - from).Dot(along) / along.LengthSquared(), 0f, 1f) : 0f;
				if ((from + along * t).DistanceTo(enemy.SimPosition) > Enemy.Radius)
					continue;
				off = true;
				at = enemy.SimPosition;
				enemy.QueueFree();
				_enemies.Remove(enemy.Id);
				break;
			}
			if (!off)
				continue;
			(spent ??= new()).Add(id);
			ShowExplosion(at);
			foreach (long peer in _readyPeers)
				RpcId(peer, MethodName.Boom, _tick, at);
		}
		if (spent == null)
			return;
		foreach (int id in spent)
		{
			_torpedoes[id].QueueFree();
			_torpedoes.Remove(id);
		}
	}

	private void ShowExplosion(Vector3 at)
	{
		Explosions++;
		AddChild(new Explosion { Position = at });
	}

	/// <summary>Host: a torpedo leaves the nose, straight ahead, on top of the ship's own speed.</summary>
	private void LaunchTorpedo()
	{
		if (_tick < _torpedoReadyTick || _torpedoes.Keys.Count(id => id > 0) >= MaxTorpedoes || _torpedoesLeft <= 0)
			return;
		_torpedoesLeft--;
		_torpedoReadyTick = _tick + (int)(TorpedoReload * Engine.PhysicsTicksPerSecond);
		var from = _ship.SimTransform;
		var torpedo = new Torpedo { Id = ++_nextTorpedo };
		torpedo.Name = "Torpedo" + torpedo.Id;
		AddChild(torpedo);
		torpedo.Place(from * Torpedo.LaunchPoint, _ship.Velocity - from.Basis.Z * Torpedo.Speed);
		_torpedoes[torpedo.Id] = torpedo;
		TorpedoesLaunched++;
	}

	/// <summary>Host: the drone drops out from under the bridge, pointing the way the ship points.</summary>
	private void LaunchDrone()
	{
		var from = _ship.SimTransform;
		var ahead = -from.Basis.Z;
		_drone = new Drone { Name = "Drone" };
		AddChild(_drone);
		_drone.Place(from * Drone.LaunchPoint, _ship.Velocity, Mathf.Atan2(-ahead.X, -ahead.Z), Mathf.Asin(Mathf.Clamp(ahead.Y, -1f, 1f)));
	}

	/// <summary>Host: one tick of flight from the pilot's queued inputs.</summary>
	private void FlyShip(float dt)
	{
		if (_pilotId == 0)
		{
			_pilotQueue.Clear();
			_pilotPrimed = false;
			_ship.Fly(default, false, dt);
			return;
		}
		if (_pilotId == MyId)
		{
			// The host's own input is already here, one per tick.
			while (_pilotQueue.Count > 0)
				FlyInput(_pilotQueue.Dequeue(), dt);
			return;
		}
		// A remote pilot's inputs arrive unevenly. Wait until a few are queued,
		// then fly exactly one per tick (two if we fall behind), so the ship
		// moves evenly for everyone watching.
		while (_pilotQueue.Count > 0 && _pilotQueue.Peek().Seq <= _pilotAck)
			_pilotQueue.Dequeue(); // stood in for by a guess already (below)
		if (!_pilotPrimed && _pilotQueue.Count >= PilotBuffer)
			_pilotPrimed = true;
		if (!_pilotPrimed)
		{
			_ship.Fly(default, true, dt);
			return;
		}
		if (_pilotQueue.Count == 0)
		{
			// The next input is late. Guess it's the same as the last one and fly
			// that in its place, so the ship keeps moving evenly; when the real
			// one arrives it is skipped, and the pilot's own copy is corrected by
			// however much the guess was off (usually nothing).
			_pilotQuiet += dt;
			if (_pilotQuiet > 0.3)
			{
				_ship.Fly(default, true, dt); // lost touch with the pilot: drift
				return;
			}
			var guess = _pilotInput;
			guess.Seq = _pilotAck + 1;
			FlyInput(guess, dt, heard: false);
			return;
		}
		int steps = _pilotQueue.Count > PilotBuffer * 2 ? 2 : 1;
		for (int k = 0; k < steps && _pilotQueue.Count > 0; k++)
			FlyInput(_pilotQueue.Dequeue(), dt);
	}

	private void FlyInput(PlayerInput input, float dt, bool heard = true)
	{
		_ship.Fly(input, true, dt);
		_pilotInput = input;
		_pilotAck = input.Seq;
		if (heard)
			_pilotQuiet = 0;
	}

	private void HoldAtHelm(PlayerCharacter c)
	{
		// The pilot looks straight ahead out of the cockpit window; the mouse steers the ship instead.
		c.Respawn(Ship.HelmSeat);
		c.SetLook(0f, 0f);
		if (c.PeerId == MyId)
		{
			_lookYaw = 0f;
			_lookPitch = 0f;
		}
	}

	/// <summary>Keeps someone at their console. They can look about, but not walk off.</summary>
	private static void HoldAtStation(PlayerCharacter c, int seat, PlayerInput input)
	{
		c.Respawn(Ship.StationSeats[seat]);
		// While they fly the drone their look is the drone's: the body keeps facing the console.
		if (input.Drone)
			c.SetLook(Ship.StationYaw[seat], -0.3f);
		else
			c.SetLook(input.Yaw, input.Pitch);
	}

	/// <summary>Takes a player who left (or was dropped) off whatever station they manned.</summary>
	private void Unseat(long id)
	{
		int seat = StationOf(id);
		if (seat < 0)
			return;
		_crew[seat] = 0;
		if (seat == Ship.DroneStation)
		{
			_droneFlown = false;
			_droneInput = default;
		}
	}

	// --- Players ------------------------------------------------------------------------------

	/// <summary>Adds and removes bodies to match the lobby's player list.</summary>
	private void SyncCharacters()
	{
		var players = Network.Instance.Players;
		foreach (var id in _characters.Keys.Where(id => !players.ContainsKey(id)).ToList())
		{
			_characters[id].QueueFree();
			_characters.Remove(id);
			Unseat(id);
		}
		foreach (var id in players.Keys.OrderBy(id => id))
		{
			if (_characters.ContainsKey(id))
				continue;
			// The host's slot numbers keep colours and spawn points the same on
			// every machine, also for someone joining a game in progress.
			int slot = Network.Instance.SlotOf(id);
			var c = new PlayerCharacter
			{
				Name = id.ToString(),
				PeerId = id,
				PlayerName = players[id],
				Tint = Tints[slot % Tints.Length],
				SpawnPoint = Ship.SpawnPoint(slot),
			};
			c.VisualParent = _ship.Players;
			_characters[id] = c;
			_deckSpace.AddChild(c);
		}
	}

	private void OnPeerDisconnected(long id)
	{
		_readyPeers.Remove(id);
		Unseat(id);
	}

	// --- Messages to the host ---------------------------------------------------------------

	[Rpc(MultiplayerApi.RpcMode.AnyPeer, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
	private void ClientReady()
	{
		if (!Multiplayer.IsServer())
			return;
		long id = Multiplayer.GetRemoteSenderId();
		_readyPeers.Add(id);
		RpcId(id, MethodName.SetupField, _field.Seed, _field.Time);
		RpcId(id, MethodName.ApplyTuning, _ship.TopSpeed, _ship.BoostFactor, _ship.MaxTurnRate);
	}

	/// <summary>Debug menu: anyone may ask the host to change the ship's flight tuning; the host tells everyone.</summary>
	[Rpc(MultiplayerApi.RpcMode.AnyPeer, CallLocal = true, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
	private void RequestTuning(float topSpeed, float boost, float turnRate)
	{
		if (!Multiplayer.IsServer())
			return;
		topSpeed = Mathf.Clamp(topSpeed, 1f, 1000f);
		boost = Mathf.Clamp(boost, 1f, 20f);
		turnRate = Mathf.Clamp(turnRate, 0.1f, 20f);
		ApplyTuning(topSpeed, boost, turnRate);
		foreach (long peer in _readyPeers)
			RpcId(peer, MethodName.ApplyTuning, topSpeed, boost, turnRate);
	}

	[Rpc(MultiplayerApi.RpcMode.AnyPeer, TransferMode = MultiplayerPeer.TransferModeEnum.UnreliableOrdered)]
	private void SubmitInputs(Godot.Collections.Array packed)
	{
		if (!Multiplayer.IsServer())
			return;
		Network.Instance.Heard(Multiplayer.GetRemoteSenderId());
		var c = CharacterOf(Multiplayer.GetRemoteSenderId());
		if (c == null)
			return;
		for (int i = 0; i + 6 < packed.Count; i += 7)
		{
			int seq = packed[i].AsInt32();
			if (seq <= c.LastQueuedSeq)
				continue; // already have it from an earlier packet
			c.LastQueuedSeq = seq;
			c.Pending.Enqueue(PlayerInput.From(seq, packed[i + 1].AsVector2(), packed[i + 2].AsInt32(),
				packed[i + 3].AsSingle(), packed[i + 4].AsSingle(), packed[i + 5].AsVector3(), packed[i + 6].AsVector3()));
		}
		while (c.Pending.Count > 10)
			c.Pending.Dequeue(); // a burst after a stall: skip ahead rather than fall behind
	}

	[Rpc(MultiplayerApi.RpcMode.AnyPeer, CallLocal = true, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
	private void Use()
	{
		if (!Multiplayer.IsServer())
			return;
		long sender = Multiplayer.GetRemoteSenderId();
		if (sender == 0)
			sender = 1; // called locally by the host
		var c = CharacterOf(sender);
		if (c == null)
			return;
		int seat = StationOf(sender);
		int near = seat < 0 ? Ship.StationNear(c.Position) : -1;
		if (seat == Ship.DroneStation && _droneFlown)
		{
			// Back from the drone to the console. The drone stays where it is.
			_droneFlown = false;
			_droneInput = default;
		}
		else if (seat >= 0)
		{
			_crew[seat] = 0;
			c.Respawn(Ship.StationExits[seat]);
		}
		else if (near == Ship.Helm && _pilotId == 0)
		{
			_pilotId = sender;
			_pilotInput = default;
			_pilotQueue.Clear();
			_pilotPrimed = false;
			_pilotAck = 0;
			HoldAtHelm(c);
		}
		else if (near > Ship.Helm && _crew[near] == 0)
		{
			_crew[near] = sender;
			c.Respawn(Ship.StationSeats[near]);
		}
		else if (Ship.LadderFrom(c.Position, c.Pitch, out var to, out _, out _))
		{
			c.Respawn(to);
		}
	}

	[Rpc(MultiplayerApi.RpcMode.AnyPeer, CallLocal = true, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
	private void Act(int what)
	{
		if (!Multiplayer.IsServer())
			return;
		long sender = Multiplayer.GetRemoteSenderId();
		if (sender == 0)
			sender = 1; // called locally by the host
		int seat = StationOf(sender);
		if (seat == Ship.Helm && what == ActLights)
		{
			_lightsOn = !_lightsOn;
		}
		else if (seat == Ship.Captain && what == ActEmergency)
		{
			_emergency = !_emergency;
		}
		else if (seat >= Ship.MixFrontPort && (what == ActMixMatter || what == ActMixAnti))
		{
			ref float anti = ref _mix[seat - Ship.MixFrontPort];
			anti = Mathf.Clamp(anti + (what == ActMixAnti ? MixStep : -MixStep), 0f, 100f);
		}
		else if (seat == Ship.Engineering && (what == ActRaise || what == ActLower))
		{
			_output = Mathf.Clamp(_output + (what == ActRaise ? OutputStep : -OutputStep), 0f, MaxOutput);
		}
		else if (seat == Ship.Weapons && what == ActMain)
		{
			LaunchTorpedo();
		}
		else if (seat == Ship.DroneStation && what == ActMain)
		{
			if (_drone == null)
				LaunchDrone();
			_droneFlown = true;
			_droneInput = default;
		}
		else if (seat == Ship.DroneStation && what == ActOther && _drone != null)
		{
			_drone.QueueFree();
			_drone = null;
			_droneFlown = false;
			_droneInput = default;
		}
	}

	// --- Messages from the host ---------------------------------------------------------------

	private void BroadcastSnapshot()
	{
		if (_readyPeers.Count == 0)
			return;
		var bodies = new Godot.Collections.Array();
		foreach (var c in _characters.Values)
		{
			bodies.Add(c.PeerId);
			bodies.Add(c.Position);
			bodies.Add(c.Yaw);
			bodies.Add(c.Pitch);
			bodies.Add(c.LastAppliedSeq);
			bodies.Add(c.LocalVelocity);
		}
		// Who mans the other stations, the ship's state, the drone, then every torpedo and every enemy ship.
		var things = new Godot.Collections.Array();
		for (int s = 1; s < Ship.StationCount; s++)
			things.Add(_crew[s]);
		things.Add(_lightsOn);
		things.Add(_torpedoesLeft);
		things.Add(_output);
		things.Add(_heat);
		things.Add(_emergency);
		foreach (float anti in _mix)
			things.Add(anti);
		things.Add(_drone != null);
		things.Add(_droneFlown);
		things.Add(_drone?.SimPosition ?? Vector3.Zero);
		things.Add(_drone?.Velocity ?? Vector3.Zero);
		things.Add(_drone?.Yaw ?? 0f);
		things.Add(_drone?.Pitch ?? 0f);
		things.Add(_torpedoes.Count);
		foreach (var torpedo in _torpedoes.Values)
		{
			things.Add(torpedo.Id);
			things.Add(torpedo.SimPosition);
			things.Add(torpedo.Velocity);
		}
		foreach (var enemy in _enemies.Values)
		{
			things.Add(enemy.Id);
			things.Add(enemy.SimPosition);
			things.Add(enemy.Velocity);
			things.Add(enemy.Alert);
		}
		var rot = _ship.Basis.GetRotationQuaternion();
		foreach (long peer in _readyPeers)
			RpcId(peer, MethodName.Snapshot, _tick, _ship.Position, rot, _ship.Velocity, _ship.TurnRate, _pilotId, _pilotAck, _field.Time, bodies, things);
	}

	/// <summary>The host says a torpedo went off at this tick. Shown once the replay gets there.</summary>
	[Rpc(MultiplayerApi.RpcMode.Authority, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
	private void Boom(int tick, Vector3 at) => _booms.Add((tick, at));

	[Rpc(MultiplayerApi.RpcMode.Authority, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
	private void ApplyTuning(float topSpeed, float boost, float turnRate)
	{
		_ship.TopSpeed = topSpeed;
		_ship.BoostFactor = boost;
		_ship.MaxTurnRate = turnRate;
		_debug.Refresh();
	}

	[Rpc(MultiplayerApi.RpcMode.Authority, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
	private void SetupField(int seed, double time)
	{
		_field.Build(seed);
		_field.Time = time;
	}

	[Rpc(MultiplayerApi.RpcMode.Authority, TransferMode = MultiplayerPeer.TransferModeEnum.UnreliableOrdered)]
	private void Snapshot(int tick, Vector3 shipPos, Quaternion shipRot, Vector3 shipVel, Vector3 shipTurn,
		long pilot, int pilotAck, double fieldTime, Godot.Collections.Array bodies, Godot.Collections.Array things)
	{
		Network.Instance.Heard(1);
		bool wasPilot = _pilotId == MyId;
		if (wasPilot && pilot != MyId)
		{
			_lookYaw = 0f;
			_lookPitch = 0f;
		}
		_pilotId = pilot;
		if (things.Count < Ship.StationCount + 15)
			return;
		int k = 0;
		for (int s = 1; s < Ship.StationCount; s++)
			_crew[s] = things[k++].AsInt64();
		_lightsOn = things[k++].AsBool();
		_torpedoesLeft = things[k++].AsInt32();
		_output = things[k++].AsSingle();
		_heat = things[k++].AsSingle();
		_emergency = things[k++].AsBool();
		for (int i = 0; i < _mix.Length; i++)
			_mix[i] = things[k++].AsSingle();
		ApplyShipState();
		bool droneOut = things[k++].AsBool();
		_droneFlown = things[k++].AsBool();

		var snap = new Snap
		{
			Tick = tick,
			ShipPos = shipPos,
			ShipRot = shipRot,
			ShipVel = shipVel,
			ShipTurn = shipTurn,
			FieldTime = fieldTime,
			Bodies = new(),
			DroneOut = droneOut,
			DronePos = things[k++].AsVector3(),
			DroneVel = things[k++].AsVector3(),
			DroneYaw = things[k++].AsSingle(),
			DronePitch = things[k++].AsSingle(),
			Torpedoes = new(),
			Enemies = new(),
		};
		int torpedoes = things[k++].AsInt32();
		for (int n = 0; n < torpedoes && k + 2 < things.Count; n++, k += 3)
			snap.Torpedoes[things[k].AsInt32()] = (things[k + 1].AsVector3(), things[k + 2].AsVector3());
		for (; k + 3 < things.Count; k += 4)
			snap.Enemies[things[k].AsInt32()] = (things[k + 1].AsVector3(), things[k + 2].AsVector3(), things[k + 3].AsBool());
		for (int i = 0; i + 5 < bodies.Count; i += 6)
		{
			long id = bodies[i].AsInt64();
			var pos = bodies[i + 1].AsVector3();
			if (id != MyId)
				snap.Bodies[id] = (pos, bodies[i + 2].AsSingle(), bodies[i + 3].AsSingle());
			else if (StationOf(MyId) < 0)
				CharacterOf(id)?.Reconcile(bodies[i + 4].AsInt32(), pos, bodies[i + 5].AsVector3());
		}
		if (_snaps.Count == 0 || tick > _snaps[^1].Tick)
			_snaps.Add(snap);

		TrackArrival(tick);

		if (pilot == MyId)
		{
			if (!wasPilot || !_ship.Simulating)
			{
				// Just took the helm: start flying from where the host has the ship.
				_ship.SetSimState(shipPos, new Basis(shipRot), shipVel, shipTurn);
				_shipHistory.Clear();
			}
			else
			{
				ReconcileShip(pilotAck, shipPos, shipRot, shipVel, shipTurn);
			}
		}
	}

	/// <summary>
	/// Client at the helm: the host says where the ship was after our input
	/// ack. If our copy disagrees, shift it (and the inputs still in flight)
	/// by the difference.
	/// </summary>
	private void ReconcileShip(int ack, Vector3 pos, Quaternion rot, Vector3 vel, Vector3 turn)
	{
		int i = _shipHistory.FindIndex(h => h.Seq == ack);
		if (i < 0)
			return;
		// Keep the acknowledged entry: the next snapshot may acknowledge the same input again.
		_shipHistory.RemoveRange(0, i);
		var h = _shipHistory[0];
		var dPos = pos - h.Pos;
		var dVel = vel - h.Vel;
		var dRot = (rot * h.Rot.Inverse()).Normalized();
		var dTurn = turn - h.Turn;
		if (dPos.LengthSquared() < 1e-4f && dVel.LengthSquared() < 1e-4f && dRot.GetAngle() < 1e-3f && dTurn.LengthSquared() < 1e-6f)
			return;
		ShipCorrections++;
		for (int k = 0; k < _shipHistory.Count; k++)
		{
			var e = _shipHistory[k];
			_shipHistory[k] = (e.Seq, e.Pos + dPos, (dRot * e.Rot).Normalized(), e.Vel + dVel, e.Turn + dTurn);
		}
		_ship.Correct(dPos, dRot, dVel, dTurn);
	}

	/// <summary>
	/// Client: lines the host's tick count up with our clock. A snapshot can
	/// arrive late but never early, so the earliest-arriving one of the last
	/// few seconds marks the host's "now"; the spread between that and the
	/// latest-arriving one says how much delay we need to always have the
	/// next snapshot in hand.
	/// </summary>
	private void TrackArrival(int tick)
	{
		double sample = tick - _clock * Engine.PhysicsTicksPerSecond;
		_arrivals.Enqueue((_clock, sample));
		while (_arrivals.Count > 1 && _clock - _arrivals.Peek().Clock > ArrivalWindow)
			_arrivals.Dequeue();
		double newest = double.MinValue, latest = double.MaxValue;
		foreach (var (_, s) in _arrivals)
		{
			newest = System.Math.Max(newest, s);
			latest = System.Math.Min(latest, s);
		}
		InterpDelay = System.Math.Clamp(InterpTicks + (newest - latest) - 2, InterpTicks, MaxInterpTicks);
		_targetOffset = newest - InterpDelay;
		if (!_clockSynced || System.Math.Abs(_targetOffset - _tickOffset) > 30)
		{
			// First snapshot, or far out (a long stall): jump straight there.
			_tickOffset = _targetOffset;
			_clockSynced = true;
		}
	}

	/// <summary>Client: draws the ship, the field and other players as they were InterpDelay ticks ago.</summary>
	private void ShowSnapshots(double delta)
	{
		if (_snaps.Count == 0)
			return;
		// Ease the replay clock toward the target by running it slightly fast
		// or slow, never by jumping, so motion on screen stays even.
		double err = _targetOffset - _tickOffset;
		double maxStep = MaxClockSlew * delta * Engine.PhysicsTicksPerSecond;
		_tickOffset += System.Math.Clamp(err * (1 - System.Math.Exp(-2 * delta)), -maxStep, maxStep);
		double rt = _clock * Engine.PhysicsTicksPerSecond + _tickOffset;
		while (_snaps.Count > 2 && _snaps[1].Tick <= rt)
			_snaps.RemoveAt(0);

		Snap a = _snaps[0], b = a;
		float t = 0f, ahead = 0f;
		if (rt >= _snaps[^1].Tick)
		{
			// Ran past the newest snapshot (a late packet): carry on along its course briefly.
			ExtrapolatedFrames++;
			a = b = _snaps[^1];
			ahead = (float)System.Math.Min(rt - b.Tick, 15) / Engine.PhysicsTicksPerSecond;
		}
		else if (rt > _snaps[0].Tick)
		{
			b = _snaps[1];
			t = (float)((rt - a.Tick) / (b.Tick - a.Tick));
		}

		if (_pilotId != MyId)
		{
			// Curve through the two snapshots using their velocities too, so the
			// ship's speed changes smoothly when it turns or changes thrust.
			float span = (b.Tick - a.Tick) / (float)Engine.PhysicsTicksPerSecond;
			float t2 = t * t, t3 = t2 * t;
			var pos = a.ShipPos * (2 * t3 - 3 * t2 + 1) + a.ShipVel * (span * (t3 - 2 * t2 + t))
				+ b.ShipPos * (-2 * t3 + 3 * t2) + b.ShipVel * (span * (t3 - t2));
			pos += b.ShipVel * ahead;
			var basis = new Basis(a.ShipRot.Slerp(b.ShipRot, t).Normalized());
			if (ahead > 0)
				basis = Ship.Turned(basis, b.ShipTurn * ahead);
			_ship.ShowAt(pos, basis.GetRotationQuaternion(), a.ShipVel.Lerp(b.ShipVel, t), b.ShipTurn);
		}
		if (_pilotId == MyId && _shipHistory.Count > 0)
			_field.ShowTime(_pilotFieldTime + Engine.GetPhysicsInterpolationFraction() / Engine.PhysicsTicksPerSecond);
		else
			_field.ShowTime(Mathf.Lerp(a.FieldTime, b.FieldTime, t) + ahead);

		// The drone and the torpedoes, the same way; explosions when the replay reaches them.
		if (b.DroneOut)
		{
			if (_drone == null)
			{
				_drone = new Drone { Name = "Drone" };
				AddChild(_drone);
			}
			bool both = a.DroneOut;
			_drone.ShowAt((both ? a.DronePos.Lerp(b.DronePos, t) : b.DronePos) + b.DroneVel * ahead, b.DroneVel,
				both ? Mathf.LerpAngle(a.DroneYaw, b.DroneYaw, t) : b.DroneYaw, both ? Mathf.Lerp(a.DronePitch, b.DronePitch, t) : b.DronePitch);
		}
		else if (_drone != null)
		{
			_drone.QueueFree();
			_drone = null;
		}
		foreach (var (id, tb) in b.Torpedoes)
		{
			if (!_torpedoes.TryGetValue(id, out var torpedo))
			{
				torpedo = new Torpedo { Id = id, Name = "Torpedo" + id };
				AddChild(torpedo);
				_torpedoes[id] = torpedo;
			}
			var at = a.Torpedoes.TryGetValue(id, out var ta) ? ta.Pos.Lerp(tb.Pos, t) : tb.Pos;
			torpedo.ShowAt(at + tb.Vel * ahead, tb.Vel);
		}
		foreach (int id in _torpedoes.Keys.Where(id => !b.Torpedoes.ContainsKey(id)).ToList())
		{
			_torpedoes[id].QueueFree();
			_torpedoes.Remove(id);
		}
		foreach (var (id, eb) in b.Enemies)
		{
			if (!_enemies.TryGetValue(id, out var enemy))
				enemy = AddEnemy(id);
			var at = a.Enemies.TryGetValue(id, out var ea) ? ea.Pos.Lerp(eb.Pos, t) : eb.Pos;
			enemy.ShowAt(at + eb.Vel * ahead, eb.Vel, eb.Alert);
		}
		foreach (int id in _enemies.Keys.Where(id => !b.Enemies.ContainsKey(id)).ToList())
		{
			_enemies[id].QueueFree();
			_enemies.Remove(id);
		}
		for (int i = _booms.Count - 1; i >= 0; i--)
		{
			if (rt < _booms[i].Tick)
				continue;
			ShowExplosion(_booms[i].At);
			_booms.RemoveAt(i);
		}

		foreach (var (id, nb) in b.Bodies)
		{
			var c = CharacterOf(id);
			if (c == null)
				continue;
			if (a.Bodies.TryGetValue(id, out var na))
				c.ShowAt(na.Pos.Lerp(nb.Pos, t), Mathf.LerpAngle(na.Yaw, nb.Yaw, t), Mathf.Lerp(na.Pitch, nb.Pitch, t));
			else
				c.ShowAt(nb.Pos, nb.Yaw, nb.Pitch);
		}
	}
}
