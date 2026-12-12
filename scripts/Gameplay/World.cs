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
///  - One player at a time can take the helm and fly the ship.
///  - F uses what you stand next to: the helm, or a ladder (the host moves
///    you to the ladder's next level).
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
	private long _pilotId;
	private int _seq;
	private float _lookYaw, _lookPitch;
	private Vector2 _mouseTurn;
	private bool _captured;
	private double _pilotQuiet;
	private PlayerInput _pilotInput;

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
	private readonly List<(int Seq, Vector3 Pos, Quaternion Rot, Vector3 Vel)> _shipHistory = new();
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
	public int CharacterCount => _characters.Count;
	public PlayerCharacter CharacterOf(long peerId) => _characters.GetValueOrDefault(peerId);
	private long MyId => Multiplayer.GetUniqueId();

	/// <summary>For scripted tests: drive this player without a keyboard.</summary>
	public bool BotControl { get; set; }
	public Vector2 BotMove { get; set; }
	public Vector3 BotThrust { get; set; }
	public Vector3 BotTurn { get; set; }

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

		_debug = new DebugMenu { Name = "DebugMenu" };
		layer.AddChild(_debug);
		_debug.Init(_ship);
		_debug.Changed = SetTuning;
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
		if (!Multiplayer.IsServer())
		{
			_clock += delta;
			ShowSnapshots(delta);
		}
		_ship.ShowBetweenTicks((float)Engine.GetPhysicsInterpolationFraction(), (float)delta);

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
		bool piloting = _pilotId == MyId;
		_prompt.Text = "";
		if (piloting)
			_prompt.Text = "Flying the ship   ·   F to leave the helm";
		else if (me != null && NearHelm(me))
			_prompt.Text = _pilotId == 0 ? "F to take the helm" : $"{pilot} is flying";
		else if (me != null && Ship.LadderFrom(me.Position, me.Pitch, out _, out bool up, out bool bothWays))
			_prompt.Text = (up ? "F to climb up" : "F to climb down") + (bothWays ? "   ·   look up or down to choose" : "");
		_controls.Text = piloting
			? "Mouse steer   ·   W/S forward/back   ·   A/D strafe   ·   Space/Ctrl up/down   ·   Q/E roll   ·   Shift boost   ·   Esc menu"
			: "WASD move   ·   Mouse look   ·   Space jump   ·   Shift run   ·   F use helm or ladder   ·   Esc menu";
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

	/// <summary>Asks the host to use what we stand next to: the helm (take it or leave it) or a ladder.</summary>
	public void RequestUse() => RpcId(1, MethodName.Use);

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
			if (piloting)
				turn = BotTurn;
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
					_shipHistory.Add((input.Seq, _ship.Position, _ship.Basis.GetRotationQuaternion(), _ship.Velocity));
					if (_shipHistory.Count > 240)
						_shipHistory.RemoveAt(0);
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
				if (c.PeerId == _pilotId)
				{
					HoldAtHelm(c);
					_pilotQueue.Enqueue(inp);
				}
				else
				{
					c.Step(inp, dt);
				}
			}
		}
		FlyShip(dt);
		_ship.EndTick();
		BroadcastSnapshot();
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
		if (_pilotId == sender)
		{
			_pilotId = 0;
			c.Respawn(Ship.HelmExit);
		}
		else if (_pilotId == 0 && NearHelm(c))
		{
			_pilotId = sender;
			_pilotInput = default;
			_pilotQueue.Clear();
			_pilotPrimed = false;
			_pilotAck = 0;
			HoldAtHelm(c);
		}
		else if (Ship.LadderFrom(c.Position, c.Pitch, out var to, out _, out _))
		{
			c.Respawn(to);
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
			RpcId(peer, MethodName.Snapshot, _tick, _ship.Position, rot, _ship.Velocity, _ship.TurnRate, _pilotId, _pilotAck, _field.Time, bodies);
	}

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
		long pilot, int pilotAck, double fieldTime, Godot.Collections.Array bodies)
	{
		Network.Instance.Heard(1);
		bool wasPilot = _pilotId == MyId;
		if (wasPilot && pilot != MyId)
		{
			_lookYaw = 0f;
			_lookPitch = 0f;
		}
		_pilotId = pilot;

		var snap = new Snap
		{
			Tick = tick,
			ShipPos = shipPos,
			ShipRot = shipRot,
			ShipVel = shipVel,
			ShipTurn = shipTurn,
			FieldTime = fieldTime,
			Bodies = new(),
		};
		for (int i = 0; i + 5 < bodies.Count; i += 6)
		{
			long id = bodies[i].AsInt64();
			var pos = bodies[i + 1].AsVector3();
			if (id != MyId)
				snap.Bodies[id] = (pos, bodies[i + 2].AsSingle(), bodies[i + 3].AsSingle());
			else if (pilot != MyId)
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
				_ship.SetSimState(shipPos, new Basis(shipRot), shipVel);
				_shipHistory.Clear();
			}
			else
			{
				ReconcileShip(pilotAck, shipPos, shipRot, shipVel);
			}
		}
	}

	/// <summary>
	/// Client at the helm: the host says where the ship was after our input
	/// ack. If our copy disagrees, shift it (and the inputs still in flight)
	/// by the difference.
	/// </summary>
	private void ReconcileShip(int ack, Vector3 pos, Quaternion rot, Vector3 vel)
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
		if (dPos.LengthSquared() < 1e-4f && dVel.LengthSquared() < 1e-4f && dRot.GetAngle() < 1e-3f)
			return;
		ShipCorrections++;
		for (int k = 0; k < _shipHistory.Count; k++)
		{
			var e = _shipHistory[k];
			_shipHistory[k] = (e.Seq, e.Pos + dPos, (dRot * e.Rot).Normalized(), e.Vel + dVel);
		}
		_ship.Correct(dPos, dRot, dVel);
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
