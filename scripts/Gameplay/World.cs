using System.Collections.Generic;
using System.Linq;
using Chernobog.Net;
using Godot;

namespace Chernobog.Gameplay;

/// <summary>
/// The game map: one ship, one asteroid field, and a first-person body per
/// player standing on the ship's deck.
///
/// Networking (the host is the authority on everything):
///  - Every physics tick each client sends its input to the host. The host
///    simulates every body and the ship, and sends a snapshot back each tick.
///  - A client moves its own body at once from its own input (prediction)
///    and corrects it from the snapshots; everything else it shows is the
///    host's snapshot, smoothed.
///  - The asteroid field is built from a seed the host sends once.
///  - One player at a time can take the helm and fly the ship.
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
	private AsteroidField _field;
	private readonly Dictionary<long, PlayerCharacter> _characters = new();
	private readonly HashSet<long> _readyPeers = new();
	private long _pilotId;
	private int _seq;
	private float _lookYaw, _lookPitch;
	private Vector2 _mouseTurn;
	private bool _captured;
	private double _pilotQuiet;
	private PlayerInput _pilotInput;

	private Label _status, _prompt, _controls;
	private Control _pauseMenu;

	public Ship Ship => _ship;
	public AsteroidField Field => _field;
	public long PilotId => _pilotId;
	public int CharacterCount => _characters.Count;
	public PlayerCharacter CharacterOf(long peerId) => _characters.GetValueOrDefault(peerId);
	private long MyId => Multiplayer.GetUniqueId();

	/// <summary>For scripted tests: drive this player without a keyboard.</summary>
	public bool BotControl { get; set; }
	public Vector2 BotMove { get; set; }
	public Vector3 BotThrust { get; set; }

	public override void _Ready()
	{
		BuildEnvironment();
		_ship = new Ship { Name = "Ship" };
		AddChild(_ship);
		_field = new AsteroidField { Name = "Field" };
		AddChild(_field);
		BuildHud();

		Network.Instance.PlayersChanged += SyncCharacters;
		Multiplayer.PeerDisconnected += OnPeerDisconnected;
		SyncCharacters();

		if (Multiplayer.IsServer())
			_field.Build((int)GD.Randi());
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
		AddChild(new WorldEnvironment
		{
			Environment = new Godot.Environment
			{
				BackgroundMode = Godot.Environment.BGMode.Sky,
				Sky = new Sky { SkyMaterial = sky },
				AmbientLightSource = Godot.Environment.AmbientSource.Color,
				AmbientLightColor = new Color(0.55f, 0.6f, 0.7f),
				AmbientLightEnergy = 0.45f,
				TonemapMode = Godot.Environment.ToneMapper.Filmic,
			},
		});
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
		var leave = new Button { Text = "Leave game" };
		leave.Pressed += () => Network.Instance.EndSession(Multiplayer.IsServer() ? "You stopped hosting." : "");
		box.AddChild(leave);
	}

	private void SetCaptured(bool on)
	{
		_captured = on;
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

		var me = CharacterOf(MyId);
		bool piloting = _pilotId == MyId;
		_prompt.Text = "";
		if (piloting)
			_prompt.Text = "Flying the ship   ·   F to leave the helm";
		else if (me != null && NearHelm(me))
			_prompt.Text = _pilotId == 0 ? "F to take the helm" : $"{pilot} is flying";
		_controls.Text = piloting
			? "Mouse steer   ·   W/S forward/back   ·   A/D strafe   ·   Space/Ctrl up/down   ·   Q/E roll   ·   Shift boost   ·   Esc menu"
			: "WASD move   ·   Mouse look   ·   Space jump   ·   Shift run   ·   Esc menu";
	}

	// --- Local input ----------------------------------------------------------------------

	public override void _UnhandledInput(InputEvent e)
	{
		if (e is InputEventKey { Pressed: true, Echo: false } key)
		{
			if (key.Keycode == Key.Escape)
				SetCaptured(!_captured);
			else if (key.PhysicalKeycode == Key.F && _captured)
				RequestHelmToggle();
		}
		else if (e is InputEventMouseButton { Pressed: true } && !_captured && DisplayServer.GetName() != "headless")
		{
			SetCaptured(true);
		}
		else if (e is InputEventMouseMotion motion && _captured)
		{
			if (_pilotId == MyId)
			{
				_mouseTurn += new Vector2(-motion.Relative.Y, -motion.Relative.X) * PilotMouseSensitivity;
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

	public void RequestHelmToggle() => RpcId(1, MethodName.RequestHelm);

	private static float Key01(Key k) => Input.IsPhysicalKeyPressed(k) ? 1f : 0f;

	private PlayerInput GatherInput()
	{
		bool piloting = _pilotId == MyId;
		bool keys = _captured && !BotControl;
		var move = Vector2.Zero;
		var thrust = Vector3.Zero;
		var turn = Vector3.Zero;
		int flags = 0;
		if (BotControl)
		{
			move = BotMove;
			thrust = BotThrust;
		}
		else if (keys && piloting)
		{
			thrust = new Vector3(Key01(Key.D) - Key01(Key.A), Key01(Key.Space) - Key01(Key.Ctrl), Key01(Key.S) - Key01(Key.W));
			turn = new Vector3(_mouseTurn.X, _mouseTurn.Y, Key01(Key.Q) - Key01(Key.E));
			if (Input.IsPhysicalKeyPressed(Key.Shift))
				flags |= PlayerInput.BoostBit;
		}
		else if (keys)
		{
			move = new Vector2(Key01(Key.D) - Key01(Key.A), Key01(Key.S) - Key01(Key.W));
			if (Input.IsPhysicalKeyPressed(Key.Space))
				flags |= PlayerInput.JumpBit;
			if (Input.IsPhysicalKeyPressed(Key.Shift))
				flags |= PlayerInput.RunBit;
		}
		_mouseTurn = Vector2.Zero;
		return PlayerInput.From(++_seq, move, flags, _lookYaw, _lookPitch, thrust, turn);
	}

	// --- Simulation -------------------------------------------------------------------------

	public override void _PhysicsProcess(double delta)
	{
		float dt = (float)delta;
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
				}
				else
				{
					me.Step(input, _ship, dt);
					me.RecordPrediction(input.Seq);
				}
			}
			RpcId(1, MethodName.SubmitInput, input.Seq, input.Move, input.Flags, input.Yaw, input.Pitch, input.Thrust, input.Turn);
			return;
		}

		// Host: apply everyone's input, fly the ship, tell everyone.
		if (me != null)
			me.Pending.Enqueue(input);
		var pilotTurn = Vector3.Zero;
		bool pilotHeard = false;
		foreach (var c in _characters.Values)
		{
			while (c.Pending.Count > 0)
			{
				var inp = c.Pending.Dequeue();
				if (inp.Seq <= c.LastAppliedSeq)
					continue;
				c.LastAppliedSeq = inp.Seq;
				if (c.PeerId == _pilotId)
				{
					HoldAtHelm(c);
					pilotTurn += inp.Turn;
					_pilotInput = inp;
					pilotHeard = true;
				}
				else
				{
					c.Step(inp, _ship, dt);
				}
			}
		}
		_pilotQuiet = pilotHeard ? 0 : _pilotQuiet + delta;
		var flight = _pilotInput;
		flight.Turn = pilotTurn;
		if (_pilotQuiet > 0.3)
			flight.Thrust = Vector3.Zero; // lost touch with the pilot: stop pushing
		_ship.Fly(flight, _pilotId != 0, dt);
		BroadcastSnapshot();
	}

	private void HoldAtHelm(PlayerCharacter c)
	{
		c.Respawn(Ship.HelmSeat);
		c.SetLook(0f, -0.05f);
		if (c.PeerId == MyId)
		{
			_lookYaw = 0f;
			_lookPitch = -0.05f;
		}
	}

	private static bool NearHelm(PlayerCharacter c)
	{
		var d = c.Position - Ship.HelmSeat;
		return new Vector2(d.X, d.Z).Length() <= Ship.HelmReach && Mathf.Abs(d.Y) < 1.5f;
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
			if (_pilotId == id)
				_pilotId = 0;
		}
		var ids = players.Keys.OrderBy(id => id).ToList();
		for (int i = 0; i < ids.Count; i++)
		{
			long id = ids[i];
			if (_characters.ContainsKey(id))
				continue;
			var c = new PlayerCharacter
			{
				Name = id.ToString(),
				PeerId = id,
				PlayerName = players[id],
				Tint = Tints[i % Tints.Length],
				SpawnPoint = new Vector3((i % 4 - 1.5f) * 1.5f, Ship.DeckTop, 2f + (i / 4) * 2f),
			};
			_characters[id] = c;
			_ship.Players.AddChild(c);
		}
	}

	private void OnPeerDisconnected(long id)
	{
		_readyPeers.Remove(id);
		if (_pilotId == id)
			_pilotId = 0;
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
	}

	[Rpc(MultiplayerApi.RpcMode.AnyPeer, TransferMode = MultiplayerPeer.TransferModeEnum.UnreliableOrdered)]
	private void SubmitInput(int seq, Vector2 move, int flags, float yaw, float pitch, Vector3 thrust, Vector3 turn)
	{
		if (!Multiplayer.IsServer())
			return;
		var c = CharacterOf(Multiplayer.GetRemoteSenderId());
		if (c == null)
			return;
		c.Pending.Enqueue(PlayerInput.From(seq, move, flags, yaw, pitch, thrust, turn));
		while (c.Pending.Count > 10)
			c.Pending.Dequeue(); // a burst after a stall: skip ahead rather than fall behind
	}

	[Rpc(MultiplayerApi.RpcMode.AnyPeer, CallLocal = true, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
	private void RequestHelm()
	{
		if (!Multiplayer.IsServer())
			return;
		long sender = Multiplayer.GetRemoteSenderId();
		if (sender == 0)
			sender = 1; // called locally by the host
		var c = CharacterOf(sender);
		if (c == null)
			return;
		if (_pilotId == sender)
		{
			_pilotId = 0;
			c.Respawn(Ship.HelmExit);
		}
		else if (_pilotId == 0 && NearHelm(c))
		{
			_pilotId = sender;
			_pilotInput = default;
			HoldAtHelm(c);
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
		var rot = _ship.Basis.GetRotationQuaternion();
		foreach (long peer in _readyPeers)
			RpcId(peer, MethodName.Snapshot, _ship.Position, rot, _ship.Velocity, _ship.TurnRate, _pilotId, _field.Time, bodies);
	}

	[Rpc(MultiplayerApi.RpcMode.Authority, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
	private void SetupField(int seed, double time)
	{
		_field.Build(seed);
		_field.Time = time;
	}

	[Rpc(MultiplayerApi.RpcMode.Authority, TransferMode = MultiplayerPeer.TransferModeEnum.UnreliableOrdered)]
	private void Snapshot(Vector3 shipPos, Quaternion shipRot, Vector3 shipVel, Vector3 shipTurn, long pilot, double fieldTime, Godot.Collections.Array bodies)
	{
		_ship.ApplySnapshot(shipPos, shipRot, shipVel, shipTurn);
		if (_pilotId == MyId && pilot != MyId)
		{
			_lookYaw = 0f;
			_lookPitch = 0f;
		}
		_pilotId = pilot;
		_field.Time = fieldTime;
		for (int i = 0; i + 5 < bodies.Count; i += 6)
		{
			var c = CharacterOf(bodies[i].AsInt64());
			if (c == null)
				continue;
			var pos = bodies[i + 1].AsVector3();
			if (c.PeerId != MyId)
				c.SetTarget(pos, bodies[i + 2].AsSingle(), bodies[i + 3].AsSingle());
			else if (pilot != MyId)
				c.Reconcile(bodies[i + 4].AsInt32(), pos, bodies[i + 5].AsVector3());
		}
	}
}
