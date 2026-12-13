using System.Collections.Generic;
using Godot;

namespace Chernobog.Gameplay;

/// <summary>
/// The ship: ShipV3, a 49 m gunship with a bridge at the front, a corridor
/// with six side rooms, an engine room aft (with the reactor in the middle
/// of it) and a crawl deck below, modelled in
/// Blender (assets/blender) and loaded from shipv3.glb. Players are
/// drawn as children of the ship, in its local space, so they ride along
/// wherever it flies, and "down" aboard is always the ship's down. (They walk
/// on a still copy of the interior; see World.DeckSpace.) The host flies it
/// from the pilot's input. A client at the helm flies its own copy too
/// (prediction) and is corrected by the host; other clients replay the host's
/// snapshots a moment behind, smoothly.
/// </summary>
public partial class Ship : AnimatableBody3D
{
	public const string ModelPath = "res://assets/models/shipv3/shipv3.glb";

	// Places aboard, in ship space (the ship flies toward -Z, +Y is up).
	// Blender's (x, y, z) in typhoon.blend's ShipV3 collection is (x, z, -y) here.
	/// <summary>Floor of the bridge (and of the whole main deck).</summary>
	public const float BridgeFloor = 0f;
	/// <summary>Floor of the crawl deck under the corridor.</summary>
	public const float LowerFloor = -2.35f;
	/// <summary>Where the pilot's feet go: behind the helm console at the front windows.</summary>
	public static readonly Vector3 HelmSeat = new(0f, BridgeFloor, -23.55f);
	/// <summary>Where the pilot stands after leaving the helm.</summary>
	public static readonly Vector3 HelmExit = new(0f, BridgeFloor, -22.3f);

	// The stations a player can man, one at a time each. Each console's place
	// comes from typhoon.blend's "Stations" collection.
	public const int Helm = 0, Weapons = 1, DroneStation = 2, Radar = 3, Captain = 4, Engineering = 5;
	/// <summary>The four fuel mix stations, one at each thruster, in the order of ThrusterNames.</summary>
	public const int MixFrontPort = 6, MixFrontStbd = 7, MixRearPort = 8, MixRearStbd = 9;
	public const int StationCount = 10;
	public static readonly string[] ThrusterNames = { "front port", "front starboard", "rear port", "rear starboard" };
	public static readonly string[] StationNames =
	{
		"the helm", "the weapons station", "the drone station", "the radar station", "the captain's chair", "the reactor station",
		"the front port thruster's fuel mix", "the front starboard thruster's fuel mix", "the rear port thruster's fuel mix", "the rear starboard thruster's fuel mix",
	};
	/// <summary>Where the player's feet go at each station.</summary>
	public static readonly Vector3[] StationSeats =
	{
		HelmSeat,
		new(1.4f, BridgeFloor, -23.55f),   // right of the helm, at the front windows
		new(-4.9f, BridgeFloor, -10.5f),   // forward port side room, console on the hull wall
		new(-4.9f, BridgeFloor, -3.3f),    // middle port side room, console on the hull wall
		new(0f, BridgeFloor, -20.1f),      // the chair behind the helm, its computer in front of it
		new(0f, BridgeFloor, 13.1f),       // engine room, at the console in front of the reactor, facing aft
		new(-14.8f, 0.83f, -16.97f),       // bridge, out at the port wall where the front thruster joins (the floor slopes up there)
		new(14.8f, 0.83f, -16.97f),
		new(-8.8f, 0.74f, 20.04f),         // engine room, in the recess that runs out to the rear thruster
		new(8.8f, 0.74f, 20.04f),
	};
	/// <summary>Where the player stands after leaving each station.</summary>
	public static readonly Vector3[] StationExits =
	{
		HelmExit,
		new(1.4f, BridgeFloor, -22.3f),
		new(-4.2f, BridgeFloor, -10.5f),
		new(-4.2f, BridgeFloor, -3.3f),
		new(1f, BridgeFloor, -20.1f),
		new(0f, BridgeFloor, 12.3f),
		new(-14f, 0.78f, -16.97f),
		new(14f, 0.78f, -16.97f),
		new(-8f, 0.62f, 20.04f),
		new(8f, 0.62f, 20.04f),
	};
	/// <summary>Which way the player faces on sitting down (0 is forward, a quarter turn is port).</summary>
	public static readonly float[] StationYaw =
	{
		0f, 0f, Mathf.Pi / 2, Mathf.Pi / 2, 0f, Mathf.Pi, Mathf.Pi / 2, -Mathf.Pi / 2, Mathf.Pi / 2, -Mathf.Pi / 2,
	};
	/// <summary>How far down the player looks on sitting down: at the console's screen, or out of the windows.</summary>
	public static readonly float[] StationPitch = { 0f, 0f, -0.3f, -0.55f,-0.5f, -0.5f, -0.12f, -0.12f, -0.2f, -0.2f };
	/// <summary>How close (on the floor) a player must be to a station to man it.</summary>
	public const float StationReach = 1.3f;

	/// <summary>The station a player standing at <paramref name="at"/> can reach (the nearest one), or -1.</summary>
	public static int StationNear(Vector3 at)
	{
		int best = -1;
		float bestFlat = StationReach;
		for (int i = 0; i < StationCount; i++)
		{
			var d = at - StationSeats[i];
			float flat = new Vector2(d.X, d.Z).Length();
			if (flat <= bestFlat && Mathf.Abs(d.Y) < 1.5f)
			{
				best = i;
				bestFlat = flat;
			}
		}
		return best;
	}

	/// <summary>
	/// The radar console's sloping top, where its screen goes: the picture's
	/// right is the ship's forward, its top the far (hull) edge, as seen by
	/// someone standing at the console.
	/// </summary>
	public static readonly Transform3D RadarScreenAt = new(
		new Basis(new Vector3(0, 0, -1), new Vector3(-0.950f, 0.312f, 0), new Vector3(0.312f, 0.950f, 0)),
		new Vector3(-6.062f, 0.91f, -3.325f));
	public const float RadarScreenSize = 0.66f;
	/// <summary>The captain's computer's sloping top, facing the chair.</summary>
	public static readonly Transform3D CaptainScreenAt = new(
		new Basis(new Vector3(1, 0, 0), new Vector3(0, 0.312f, -0.950f), new Vector3(0, 0.950f, 0.312f)),
		new Vector3(0f, 0.91f, -21.322f));
	public const float CaptainScreenSize = 0.56f;
	/// <summary>The reactor station's sloping top, facing forward (the reactor is behind it).</summary>
	public static readonly Transform3D EngineeringScreenAt = new(
		new Basis(new Vector3(-1, 0, 0), new Vector3(0, 0.312f, 0.950f), new Vector3(0, 0.950f, -0.312f)),
		new Vector3(0f, 0.91f, 14.332f));
	public const float EngineeringScreenSize = 0.66f;
	/// <summary>
	/// The fuel mix screens, in the order of ThrusterNames. The front ones are on
	/// the inboard face of the thruster's mount, which shows in the bridge's side
	/// wall; the rear ones on the end wall of the engine room's recess, which
	/// the rear thruster's mount is right behind.
	/// </summary>
	public static readonly Transform3D[] MixScreenAt =
	{
		new(new Basis(new Vector3(0, 0, -1), Vector3.Up, new Vector3(1, 0, 0)), new Vector3(-16.45f, 1.87f, -16.97f)),
		new(new Basis(new Vector3(0, 0, 1), Vector3.Up, new Vector3(-1, 0, 0)), new Vector3(16.45f, 1.87f, -16.97f)),
		new(new Basis(new Vector3(0, 0, -1), Vector3.Up, new Vector3(1, 0, 0)),new Vector3(-10.52f, 1.81f, 20.04f)),
		new(new Basis(new Vector3(0, 0, 1), Vector3.Up, new Vector3(-1, 0, 0)),new Vector3(10.52f, 1.81f, 20.04f)),
	};
	public static readonly Vector2 MixScreenSize = new(1.6f, 0.7f);

	/// <summary>Players start on the bridge, in two rows behind the consoles.</summary>
	public static Vector3 SpawnPoint(int index) =>
		new((index % 4 - 1.5f) * 0.9f, BridgeFloor, -18.5f + (index / 4 % 2) * 0.8f);

	public static bool OnUpperBridge(Vector3 p) =>
		p.Y > BridgeFloor - 0.3f && p.Y < BridgeFloor + 0.7f && Mathf.Abs(p.X) < 6.5f && p.Z > -25.1f && p.Z < -13.9f;

	/// <summary>
	/// Every ladder, as the places you stand at each level, bottom to top.
	/// Using a ladder moves you from one of these to the next.
	/// </summary>
	public static readonly Vector3[][] Ladders =
	{
		// Corridor shaft: the crawl deck under the hole, and the corridor floor just forward of it.
		new Vector3[] { new(0, LowerFloor, -7.05f), new(0, BridgeFloor, -8.1f) },
	};
	/// <summary>How close (on the floor) a player must be to a ladder to use it.</summary>
	public const float LadderReach = 1.1f;

	/// <summary>
	/// The ladder a player standing at <paramref name="at"/> can use, and
	/// where it takes them. With a way both up and down, looking up climbs.
	/// </summary>
	public static bool LadderFrom(Vector3 at, float pitch, out Vector3 to, out bool up, out bool bothWays)
	{
		to = default;
		up = false;
		bothWays = false;
		float best = LadderReach;
		foreach (var stops in Ladders)
		{
			for (int i = 0; i < stops.Length; i++)
			{
				var d = at - stops[i];
				float flat = new Vector2(d.X, d.Z).Length();
				if (flat >= best || Mathf.Abs(d.Y) > 0.8f)
					continue;
				best = flat;
				bool canUp = i < stops.Length - 1, canDown = i > 0;
				bothWays = canUp && canDown;
				up = canUp && (!canDown || pitch >= 0f);
				to = stops[up ? i + 1 : i - 1];
			}
		}
		return best < LadderReach;
	}

	// A big, heavy ship: it takes several seconds to get up to speed or to
	// lose it again, and it leans into a turn rather than snapping round.
	public const float DefaultAcceleration = 3.75f;
	public const float DefaultBoostFactor = 2.5f;
	public const float DefaultMaxTurnRate = 0.5f;
	public const float Drag = 0.15f; // top speed is Acceleration / Drag, 25 m/s
	public const float RollRate = 0.4f;
	/// <summary>How quickly the turn rate follows the helm: about two thirds of the way there in 1 / TurnResponse seconds.</summary>
	public const float TurnResponse = 1.5f;

	// Flight tuning. The host sets it (from the F3 debug menu) and sends it to
	// everyone, so a pilot's prediction flies the same ship as the host's.
	public float Acceleration = DefaultAcceleration;
	public float BoostFactor = DefaultBoostFactor;
	public float MaxTurnRate = DefaultMaxTurnRate; // radians per second, pitch and yaw
	/// <summary>
	/// How much of its normal thrust the reactor gives the engines: 1 at its
	/// normal output, more when the reactor station turns it up, less when down.
	/// </summary>
	public float Power = 1f;
	/// <summary>The reactor's output, 0 to 1 of its most (for its glow and hum).</summary>
	public float ReactorDrive = 0.5f;
	/// <summary>Top speed without boost at the reactor's normal output, in m/s.</summary>
	public float TopSpeed
	{
		get => Acceleration / Drag;
		set => Acceleration = value * Drag;
	}

	public const uint Layer = 1; // physics layer value of the ship's hull
	/// <summary>
	/// Render layer of everything inside the ship. The room lights only light
	/// this layer, so they don't shine through the hull onto its outside.
	/// </summary>
	public const uint InteriorRenderLayer = 2;

	/// <summary>Players' visuals are added here.</summary>
	public Node3D Players { get; private set; }

	/// <summary>Current velocity (as simulated, or as last reported by the host).</summary>
	public Vector3 Velocity { get; private set; }
	/// <summary>Local pitch, yaw and roll rates in radians per second.</summary>
	public Vector3 TurnRate { get; private set; }
	/// <summary>How many times this copy of the ship has hit an asteroid.</summary>
	public int Bumps { get; private set; }

	// Everything you can stand on or bump into inside, in ship space.
	private readonly List<(Shape3D Shape, Transform3D At)> _interior = new();

	public override void _Ready()
	{
		SyncToPhysics = false;
		CollisionLayer = Layer;
		CollisionMask = AsteroidField.Layer;
		BuildModel();
		Players = new Node3D { Name = "Players" };
		AddChild(Players);
		AddChild(new ThrusterAudio { Name = "ThrusterAudio" });
	}

	private void BuildModel()
	{
		var model = GD.Load<PackedScene>(ModelPath).Instantiate<Node3D>();
		model.Name = "Model";
		// The ladder volume is a marker for the modeller, not part of the ship.
		foreach (var marker in model.FindChildren("LadderVolume*", "", true, false))
		{
			marker.GetParent().RemoveChild(marker);
			marker.Free();
		}

		// The model comes with a collider for every floor, wall, stair and
		// prop. Players walk on a still copy of those (MakeDeckCopy), so take
		// them off the ship that flies.
		var bodies = new List<StaticBody3D>();
		CollectInterior(model, model.Transform, bodies);
		foreach (var body in bodies)
		{
			body.GetParent().RemoveChild(body);
			body.Free();
		}
		AddChild(model);
		Dress(model);

		// What asteroids hit: the chassis and each thruster, as convex pieces.
		foreach (var part in new[] { "Chassis", "ThrusterFrontPort", "ThrusterFrontStarboard", "ThrusterRearPort", "ThrusterRearStarboard" })
		{
			if (model.FindChild(part, true, false) is not MeshInstance3D shell)
				continue;
			AddChild(new CollisionShape3D
			{
				Name = shell.Name + "_Collision",
				Shape = shell.Mesh.CreateConvexShape(true, true),
				Transform = model.Transform * RelativeTo(shell, model),
			});
		}
	}

	private void CollectInterior(Node node, Transform3D toShip, List<StaticBody3D> bodies)
	{
		foreach (var child in node.GetChildren())
		{
			var at = child is Node3D n ? toShip * n.Transform : toShip;
			if (child is StaticBody3D body)
				bodies.Add(body);
			if (child is CollisionShape3D { Shape: not null } shape && node is StaticBody3D)
			{
				// The chassis is a single skin: its walls and floors must stop you from either side.
				if (shape.Shape is ConcavePolygonShape3D skin)
					skin.BackfaceCollision = true;
				_interior.Add((shape.Shape, at));
			}
			CollectInterior(child, at, bodies);
		}
	}

	private static Transform3D RelativeTo(Node3D node, Node3D ancestor)
	{
		var t = Transform3D.Identity;
		for (Node n = node; n != ancestor && n != null; n = n.GetParent())
			if (n is Node3D n3)
				t = n3.Transform * t;
		return t;
	}

	/// <summary>
	/// The model has no materials or lights of its own yet: give the parts
	/// plain colours, hang a light on every light spot the model marks
	/// ("Light_*" inside, "ThrusterLight_*" in each exhaust port), and get
	/// the door leaves ready to slide, the thruster pods ready to swivel and
	/// the reactor glowing.
	/// </summary>
	private void Dress(Node3D model)
	{
		// The chassis is a single skin seen from both sides, so nothing is culled.
		var hull = new StandardMaterial3D { AlbedoColor = new Color(0.56f, 0.58f, 0.61f), Roughness = 0.85f, Metallic = 0.1f, CullMode = BaseMaterial3D.CullModeEnum.Disabled };
		var engine = new StandardMaterial3D { AlbedoColor = new Color(0.3f, 0.33f, 0.37f), Roughness = 0.65f, Metallic = 0.3f, CullMode = BaseMaterial3D.CullModeEnum.Disabled };
		var door = new StandardMaterial3D { AlbedoColor = new Color(0.85f, 0.55f, 0.15f), Roughness = 0.7f };
		var prop = new StandardMaterial3D { AlbedoColor = new Color(0.42f, 0.47f, 0.55f), Roughness = 0.7f };
		var reactor = new StandardMaterial3D { AlbedoColor = new Color(0.2f, 0.22f, 0.26f), Roughness = 0.5f, Metallic = 0.6f };
		_reactorCore = new StandardMaterial3D
		{
			AlbedoColor = ReactorColor,
			EmissionEnabled = true,
			Emission = ReactorColor,
			EmissionEnergyMultiplier = ReactorDim,
		};
		var glass = new StandardMaterial3D
		{
			AlbedoColor = new Color(0.55f, 0.8f, 0.95f, 0.12f),
			Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
			Roughness = 0.05f,
			CullMode = BaseMaterial3D.CullModeEnum.Disabled,
		};

		foreach (var node in model.FindChildren("*", "MeshInstance3D", true, false))
		{
			var mesh = (MeshInstance3D)node;
			if (mesh.Mesh == null)
				continue;
			string name = mesh.Name;
			bool thruster = name.StartsWith("Thruster");
			if (!thruster)
				mesh.Layers |= InteriorRenderLayer;
			else
				_gimbals.Add(new Gimbal { Pod = mesh, Rest = mesh.Basis, Front = name.Contains("Front"), Port = name.Contains("Port") });
			if (name.StartsWith("ReactorCore"))
				BuildReactor(model, RelativeTo(mesh, model) * mesh.GetAabb().GetCenter());
			if (name.StartsWith("Door_"))
			{
				// The exporter keeps each leaf's "open_offset" (in Blender's axes) as an extra.
				var offset = Vector3.Zero;
				if (mesh.HasMeta("extras") && mesh.GetMeta("extras").AsGodotDictionary() is { } extras
					&& extras.TryGetValue("open_offset", out var raw) && raw.AsFloat32Array() is { Length: 3 } o)
					offset = new Vector3(o[0], o[2], -o[1]);
				// Without a way to open, leave the doorway clear (leaves have no collision).
				mesh.Visible = offset != Vector3.Zero;
				var closed = RelativeTo(mesh, model);
				var middle = closed * mesh.GetAabb().GetCenter();
				var hiss = new AudioStreamPlayer3D
				{
					Name = name + "_Hiss",
					Stream = GD.Load<AudioStream>(DoorHissPath),
					Position = middle,
					UnitSize = 3f,
					MaxDistance = 30f,
					VolumeDb = -8f,
				};
				model.AddChild(hiss);
				_doors.Add(new Door { Leaf = mesh, Closed = mesh.Position, Slide = offset, Middle = middle, Hiss = hiss });
			}
			mesh.MaterialOverride =
				name.StartsWith("Glass") ? glass
				: thruster ? engine
				: name.StartsWith("Door_") ? door
				: name.StartsWith("Chassis") ? hull
				: name.StartsWith("ReactorCore") ? _reactorCore
				: name.StartsWith("Reactor") ? reactor
				: prop;
		}

		foreach (var node in model.FindChildren("Light_*", "Node3D", true, false))
		{
			var lamp = new OmniLight3D
			{
				Name = node.Name + "_Lamp",
				Position = RelativeTo((Node3D)node, model).Origin,
				OmniRange = 8f,
				LightEnergy = CabinLight,
				LightColor = CabinWhite,
				LightCullMask = InteriorRenderLayer,
			};
			model.AddChild(lamp);
			_cabinLights.Add(lamp);
		}
		// Headlights on the nose, off until the helm switches them on. A spot light shines along its -Z: forward.
		foreach (var node in model.FindChildren("HeadLight_*", "Node3D", true, false))
		{
			var lamp = new SpotLight3D
			{
				Name = node.Name + "_Lamp",
				Position = RelativeTo((Node3D)node, model).Origin,
				SpotRange = 320f,
				SpotAngle = 24f,
				SpotAttenuation = 0.5f,
				LightEnergy = 14f,
				LightColor = new Color(1f, 0.97f, 0.9f),
				Visible = false,
			};
			model.AddChild(lamp);
			_headLights.Add(lamp);
		}
		foreach (var node in model.FindChildren("ThrusterLight_*", "Node3D", true, false))
		{
			// Hang the glow on its pod ("ThrusterLight_FrontPort" on "ThrusterFrontPort"), so it swivels with it.
			var at = RelativeTo((Node3D)node, model).Origin;
			string podName = "Thruster" + ((string)node.Name).Substring("ThrusterLight_".Length);
			Node3D pod = _gimbals.Find(g => g.Pod.Name == podName)?.Pod;
			var glow = new OmniLight3D
			{
				Name = node.Name + "_Glow",
				Position = pod != null ? RelativeTo(pod, model).AffineInverse() * at : at,
				OmniRange = 9f,
				LightEnergy = ThrusterIdle,
				LightColor = new Color(0.45f, 0.75f, 1f),
			};
			(pod ?? model).AddChild(glow);
			_thrusterGlows.Add(glow);
		}
	}

	/// <summary>The reactor's light and hum, in the middle of its glowing core.</summary>
	private void BuildReactor(Node3D model, Vector3 at)
	{
		_reactorLight = new OmniLight3D
		{
			Name = "ReactorLight",
			Position = at,
			OmniRange = 14f,
			LightEnergy = 1f,
			LightColor = ReactorColor,
			LightCullMask = InteriorRenderLayer,
		};
		model.AddChild(_reactorLight);
		_reactorHum = new AudioStreamPlayer3D
		{
			Name = "ReactorHum",
			Stream = GD.Load<AudioStream>(ReactorHumPath),
			Position = at,
			UnitSize = 4f,
			MaxDistance = 40f,
			VolumeDb = -6f,
			Autoplay = true,
		};
		model.AddChild(_reactorHum);
	}

	// --- Doors, thruster pods and glow, reactor: looks only, worked out on every machine from what it already shows ---

	private sealed class Door
	{
		public MeshInstance3D Leaf;
		public Vector3 Closed, Slide, Middle;
		public float Open; // 0 closed, 1 open
		public bool Opening;
		public AudioStreamPlayer3D Hiss;
	}

	private sealed class Gimbal
	{
		public MeshInstance3D Pod;
		public Basis Rest;
		public bool Front, Port;
		public Vector2 Tilt; // x: exhaust down (radians), y: exhaust to starboard
	}

	private readonly List<Door> _doors = new();
	private readonly List<OmniLight3D> _thrusterGlows = new();
	private readonly List<Gimbal> _gimbals = new();
	private readonly List<SpotLight3D> _headLights = new();
	private bool _lightsOn;

	/// <summary>The headlights on the nose. The helm switches them; the host tells everyone.</summary>
	public bool LightsOn
	{
		get => _lightsOn;
		set
		{
			_lightsOn = value;
			foreach (var lamp in _headLights)
				lamp.Visible = value;
		}
	}
	public int HeadLightCount => _headLights.Count;

	private const float CabinLight = 0.9f, EmergencyLight = 0.45f;
	private static readonly Color CabinWhite = new(1f, 0.96f, 0.88f), EmergencyRed = new(1f, 0.06f, 0.04f);
	private readonly List<OmniLight3D> _cabinLights = new();
	private bool _emergency;

	/// <summary>Emergency lighting inside: dim red instead of bright white. The captain switches it; the host tells everyone.</summary>
	public bool Emergency
	{
		get => _emergency;
		set
		{
			_emergency = value;
			foreach (var lamp in _cabinLights)
			{
				lamp.LightColor = value ? EmergencyRed : CabinWhite;
				lamp.LightEnergy = value ? EmergencyLight : CabinLight;
			}
		}
	}
	public int CabinLightCount => _cabinLights.Count;

	public const string DoorHissPath = "res://assets/audio/door_hiss.wav";
	/// <summary>How many times a door has started to open or close on this machine (for tests).</summary>
	public int DoorHisses { get; private set; }

	public const string ReactorHumPath = "res://assets/audio/reactor_hum.wav";
	private static readonly Color ReactorColor = new(0.3f, 1f, 0.85f);
	private const float ReactorDim = 1.2f, ReactorBright = 4.5f;
	/// <summary>Seconds from one pulse of the reactor to the next (the hum throbs at the same pace).</summary>
	public const float ReactorPulseSeconds = 2f;
	private StandardMaterial3D _reactorCore;
	private OmniLight3D _reactorLight;
	private AudioStreamPlayer3D _reactorHum;
	private float _reactorTime;
	/// <summary>How brightly the reactor glows right now, 0 to 1 (for tests).</summary>
	public float ReactorLevel { get; private set; }
	public bool HasReactor => _reactorLight != null;

	// The pods swivel on their mounts to point their exhaust against the way
	// the helm is pushing or turning the ship. They sit close beside the
	// hull, so they tilt up and down much further than they swing sideways.
	// Sideways, a pod swings its tail well out from the hull but only a little in toward it.
	public const float GimbalTilt = 0.32f, GimbalSwingOut = 0.26f, GimbalSwingIn = 0.05f; // radians: about 18, 15 and 3 degrees
	private const float GimbalRate = 2.5f;
	private Vector3 _lastVel;
	private bool _hasLastVel;
	private Vector3 _push; // thrust worked out from how the velocity changes, in ship space, 1 = full
	/// <summary>The most any pod is tilted or swung right now, in radians (for tests).</summary>
	public float GimbalNow
	{
		get
		{
			float most = 0f;
			foreach (var g in _gimbals)
				most = Mathf.Max(most, Mathf.Max(Mathf.Abs(g.Tilt.X), Mathf.Abs(g.Tilt.Y)));
			return most;
		}
	}
	/// <summary>Where the reactor stands, in ship space (zero without one).</summary>
	public Vector3 ReactorAt => _reactorLight?.Position ?? Vector3.Zero;

	public override void _PhysicsProcess(double delta)
	{
		// Thrust = change of velocity plus what drag took away. Worked out from
		// the motion rather than the helm's keys, so it is the same for the
		// pilot, the host and everyone watching the replay.
		var v = Velocity;
		var push = Vector3.Zero;
		if (_hasLastVel)
		{
			var accel = (v - _lastVel) / (float)delta + v * Drag;
			if (accel.Length() > 0.3f)
				push = (Basis.Inverse() * accel / Mathf.Max(Acceleration * Mathf.Max(Power, 0.2f), 0.01f)).LimitLength(1f);
		}
		_lastVel = v;
		_hasLastVel = true;
		_push = _push.Lerp(push, 1f - Mathf.Exp(-6f * (float)delta));
	}

	/// <summary>A door slides open while anyone is this close to it (on the floor).</summary>
	public const float DoorReach = 2.6f;
	public const float DoorSeconds = 0.3f;
	private const float ThrusterIdle = 0.6f, ThrusterFull = 5f;

	public override void _Process(double delta)
	{
		foreach (var door in _doors)
		{
			bool near = false;
			foreach (var child in Players.GetChildren())
			{
				if (child is not Node3D player)
					continue;
				var d = player.Position - door.Middle;
				if (new Vector2(d.X, d.Z).Length() < DoorReach && d.Y > -3f && d.Y < 1f)
				{
					near = true;
					break;
				}
			}
			if (near != door.Opening)
			{
				// Starting to open or to close: a hiss of air.
				door.Opening = near;
				door.Hiss.PitchScale = near ? 1.1f : 0.9f;
				door.Hiss.Play();
				DoorHisses++;
			}
			door.Open = Mathf.MoveToward(door.Open, near ? 1f : 0f, (float)delta / DoorSeconds);
			door.Leaf.Position = door.Closed + door.Slide * Mathf.SmoothStep(0f, 1f, door.Open);
		}

		// Each pod points its exhaust down to push up, to port to push to
		// starboard, and front and rear (or port and starboard) pods tilt
		// opposite ways to pitch, yaw and roll.
		var turn = TurnRate / Mathf.Max(MaxTurnRate, 0.01f);
		turn = new Vector3(Mathf.Clamp(turn.X, -1f, 1f), Mathf.Clamp(turn.Y, -1f, 1f), Mathf.Clamp(TurnRate.Z / RollRate, -1f, 1f));
		float ease = 1f - Mathf.Exp(-GimbalRate * (float)delta);
		foreach (var g in _gimbals)
		{
			float fore = g.Front ? 1f : -1f, side = g.Port ? -1f : 1f;
			// Swing is the exhaust going to starboard: outward for a starboard pod, inward for a port one.
			float swing = Mathf.Clamp(-_push.X + fore * turn.Y, -1f, 1f);
			var want = new Vector2(
				Mathf.Clamp(_push.Y + fore * turn.X + side * turn.Z, -1f, 1f) * GimbalTilt,
				swing * (swing * side > 0f ? GimbalSwingOut : GimbalSwingIn));
			g.Tilt = g.Tilt.Lerp(want, ease);
			g.Pod.Basis = new Basis(Vector3.Right, g.Tilt.X) * new Basis(Vector3.Up, g.Tilt.Y) * g.Rest;
		}

		// The reactor swells and fades, light and hum together.
		if (_reactorLight != null)
		{
			_reactorTime += (float)delta * Mathf.Lerp(0.6f, 1.6f, ReactorDrive);
			ReactorLevel = 0.5f - 0.5f * Mathf.Cos(_reactorTime / ReactorPulseSeconds * Mathf.Tau);
			// Turned up, it glows brighter and hums higher and louder; turned right down it barely shows.
			float drive = 0.25f + 1.5f * ReactorDrive;
			_reactorCore.EmissionEnergyMultiplier = Mathf.Lerp(ReactorDim, ReactorBright, ReactorLevel) * drive;
			_reactorLight.LightEnergy = Mathf.Lerp(0.6f, 2.4f, ReactorLevel) * drive;
			_reactorHum.VolumeDb = Mathf.Lerp(-10f, -4f, ReactorLevel) + Mathf.Lerp(-8f, 4f, ReactorDrive);
			_reactorHum.PitchScale = Mathf.Lerp(0.8f, 1.25f, ReactorDrive);
		}

		// The exhaust ports glow brighter the faster the ship is going.
		float push = Mathf.Clamp(Velocity.Length() / TopSpeed, 0f, 1f);
		foreach (var glow in _thrusterGlows)
			glow.LightEnergy = Mathf.Lerp(ThrusterIdle, ThrusterFull, push);
	}

	private static bool HasAncestor(Node node, string name, Node stopAt)
	{
		for (var n = node.GetParent(); n != null && n != stopAt; n = n.GetParent())
			if (n.Name == name)
				return true;
		return false;
	}

	/// <summary>
	/// A still copy of everything you can stand on or bump into aboard, for
	/// players to walk on in the deck's own physics space.
	/// </summary>
	public StaticBody3D MakeDeckCopy()
	{
		var body = new StaticBody3D { Name = "Deck", CollisionLayer = Layer, CollisionMask = 0 };
		foreach (var (shape, at) in _interior)
			body.AddChild(new CollisionShape3D { Shape = shape, Transform = at });
		return body;
	}

	/// <summary>
	/// Flies one tick from one pilot input. The host does this for every
	/// input the pilot sends; a client at the helm does it too, to predict.
	/// Call between BeginTick and EndTick.
	/// </summary>
	public void Fly(PlayerInput input, bool hasPilot, float dt)
	{
		// The helm asks for a turn rate; the ship's own rate eases toward it,
		// so it leans into a turn and carries on a little after the helm lets go.
		var want = Vector3.Zero;
		var thrust = Vector3.Zero;
		if (hasPilot)
		{
			want = new Vector3(
				Mathf.Clamp(input.Turn.X / dt, -MaxTurnRate, MaxTurnRate),
				Mathf.Clamp(input.Turn.Y / dt, -MaxTurnRate, MaxTurnRate),
				Mathf.Clamp(input.Turn.Z, -1f, 1f) * RollRate);
			thrust = input.Thrust * Acceleration * Power * (input.Boost ? BoostFactor : 1f);
		}
		TurnRate = TurnRate.Lerp(want, 1f - Mathf.Exp(-TurnResponse * dt));
		Basis = Turned(Basis, TurnRate * dt);

		var v = Velocity + Basis * thrust * dt;
		v *= Mathf.Exp(-Drag * dt);
		var hit = MoveAndCollide(v * dt);
		if (hit != null)
		{
			// Bump off asteroids: lose most of the speed into the rock and slide along it.
			var n = hit.GetNormal();
			Bumps++;
			v = v.Slide(n) * 0.6f;
			MoveAndCollide(hit.GetRemainder().Slide(n));
		}
		Velocity = v;
	}

	public static Basis Turned(Basis b, Vector3 turn)
	{
		// Turn about the ship's own axes: mouse up = nose up, mouse right = turn right, Q = roll left.
		return (b * new Basis(Vector3.Right, turn.X) * new Basis(Vector3.Up, turn.Y) * new Basis(Vector3.Back, turn.Z)).Orthonormalized();
	}

	// --- Simulated ship (host, or the client at the helm) ---------------------------------
	//
	// The simulation moves in physics ticks (60 a second) but screens refresh
	// faster, so between ticks the ship is drawn part way from the previous
	// tick's place to the current one. BeginTick puts it back on the true
	// place before the next tick runs.

	private Transform3D _simPrev = Transform3D.Identity;
	private Transform3D _simNow = Transform3D.Identity;
	private bool _simulating;

	public bool Simulating => _simulating;
	/// <summary>Where the simulation has the ship (not where it is drawn between ticks).</summary>
	public Transform3D SimTransform => _simulating ? _simNow : Transform;

	public void BeginTick()
	{
		if (!_simulating)
		{
			_simulating = true;
			_simNow = Transform;
		}
		Transform = _simNow;
		_simPrev = _simNow;
	}

	public void EndTick() => _simNow = Transform;

	// A correction from the host moves the simulated ship at once, but the
	// drawn ship eases over to it so the view doesn't jump.
	private Vector3 _easePos;
	private Quaternion _easeRot = Quaternion.Identity;

	/// <summary>Draws the ship between the last two ticks; fraction is how far into the next tick we are.</summary>
	public void ShowBetweenTicks(float fraction, float delta)
	{
		if (!_simulating)
			return;
		float fade = 1f - Mathf.Exp(-8f * delta);
		_easePos = _easePos.Lerp(Vector3.Zero, fade);
		_easeRot = _easeRot.Slerp(Quaternion.Identity, fade);
		var t = _simPrev.InterpolateWith(_simNow, fraction);
		Transform = new Transform3D(new Basis(_easeRot) * t.Basis, t.Origin + _easePos);
	}

	/// <summary>Client at the helm: shifts the simulated ship by the host's correction, easing the view over.</summary>
	public void Correct(Vector3 dPos, Quaternion dRot, Vector3 dVel, Vector3 dTurn)
	{
		TurnRate += dTurn;
		var rot = new Basis(dRot);
		_simNow = new Transform3D((rot * _simNow.Basis).Orthonormalized(), _simNow.Origin + dPos);
		_simPrev = new Transform3D((rot * _simPrev.Basis).Orthonormalized(), _simPrev.Origin + dPos);
		Transform = _simNow;
		Velocity += dVel;
		if (dPos.Length() > 20f)
		{
			_easePos = Vector3.Zero;
			_easeRot = Quaternion.Identity;
			return;
		}
		_easePos -= dPos;
		_easeRot = (dRot.Inverse() * _easeRot).Normalized();
	}

	/// <summary>Sets the simulated state outright (taking the helm, or a correction from the host).</summary>
	public void SetSimState(Vector3 pos, Basis basis, Vector3 velocity, Vector3 turnRate)
	{
		TurnRate = turnRate;
		Transform = new Transform3D(basis.Orthonormalized(), pos);
		_simNow = Transform;
		_simPrev = _simNow;
		_simulating = true;
		_easePos = Vector3.Zero;
		_easeRot = Quaternion.Identity;
		Velocity = velocity;
	}

	/// <summary>Client watching someone else fly: the snapshot buffer places the ship directly.</summary>
	public void ShowAt(Vector3 pos, Quaternion rot, Vector3 velocity, Vector3 turnRate)
	{
		_simulating = false;
		Transform = new Transform3D(new Basis(rot), pos);
		Velocity = velocity;
		TurnRate = turnRate;
	}
}
