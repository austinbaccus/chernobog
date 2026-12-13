using System.Collections.Generic;
using Godot;

namespace Chernobog.Gameplay;

/// <summary>
/// The ship: ShipV3, a 49 m gunship with a bridge at the front, a corridor
/// with six side rooms, an engine room aft and a crawl deck below, modelled in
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
	/// <summary>How close (on the floor) a player must be to take the helm.</summary>
	public const float HelmReach = 2.2f;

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

	public const float DefaultAcceleration = 22f;
	public const float DefaultBoostFactor = 3f;
	public const float DefaultMaxTurnRate = 2.5f;
	public const float Drag = 0.45f; // top speed is Acceleration / Drag, about 50 m/s
	public const float RollRate = 1.2f;

	// Flight tuning. The host sets it (from the F3 debug menu) and sends it to
	// everyone, so a pilot's prediction flies the same ship as the host's.
	public float Acceleration = DefaultAcceleration;
	public float BoostFactor = DefaultBoostFactor;
	public float MaxTurnRate = DefaultMaxTurnRate; // radians per second from the mouse
	/// <summary>Top speed without boost, in m/s.</summary>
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
		foreach (var part in new[] { "Chssis", "ThrusterFrontPort", "ThrusterFrontStarboard", "ThrusterRearPort", "ThrusterRearStarboard" })
		{
			if (model.FindChild(part, true, false) is not MeshInstance3D shell)
				continue;
			AddChild(new CollisionShape3D
			{
				Name = part + "_Collision",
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
	/// the door leaves ready to slide.
	/// </summary>
	private void Dress(Node3D model)
	{
		// The chassis is a single skin seen from both sides, so nothing is culled.
		var hull = new StandardMaterial3D { AlbedoColor = new Color(0.56f, 0.58f, 0.61f), Roughness = 0.85f, Metallic = 0.1f, CullMode = BaseMaterial3D.CullModeEnum.Disabled };
		var engine = new StandardMaterial3D { AlbedoColor = new Color(0.3f, 0.33f, 0.37f), Roughness = 0.65f, Metallic = 0.3f, CullMode = BaseMaterial3D.CullModeEnum.Disabled };
		var door = new StandardMaterial3D { AlbedoColor = new Color(0.85f, 0.55f, 0.15f), Roughness = 0.7f };
		var prop = new StandardMaterial3D { AlbedoColor = new Color(0.42f, 0.47f, 0.55f), Roughness = 0.7f };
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
				_doors.Add(new Door { Leaf = mesh, Closed = mesh.Position, Slide = offset, Middle = closed * mesh.GetAabb().GetCenter() });
			}
			mesh.MaterialOverride =
				name.StartsWith("Glass") ? glass
				: thruster ? engine
				: name.StartsWith("Door_") ? door
				: name.StartsWith("Chssis") ? hull
				: prop;
		}

		foreach (var node in model.FindChildren("Light_*", "Node3D", true, false))
		{
			model.AddChild(new OmniLight3D
			{
				Name = node.Name + "_Lamp",
				Position = RelativeTo((Node3D)node, model).Origin,
				OmniRange = 8f,
				LightEnergy = 0.9f,
				LightColor = new Color(1f, 0.96f, 0.88f),
				LightCullMask = InteriorRenderLayer,
			});
		}
		foreach (var node in model.FindChildren("ThrusterLight_*", "Node3D", true, false))
		{
			var glow = new OmniLight3D
			{
				Name = node.Name + "_Glow",
				Position = RelativeTo((Node3D)node, model).Origin,
				OmniRange = 9f,
				LightEnergy = ThrusterIdle,
				LightColor = new Color(0.45f, 0.75f, 1f),
			};
			model.AddChild(glow);
			_thrusterGlows.Add(glow);
		}
	}

	// --- Doors and thruster glow: looks only, worked out on every machine from what it already shows ---

	private sealed class Door
	{
		public MeshInstance3D Leaf;
		public Vector3 Closed, Slide, Middle;
		public float Open; // 0 closed, 1 open
	}

	private readonly List<Door> _doors = new();
	private readonly List<OmniLight3D> _thrusterGlows = new();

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
			door.Open = Mathf.MoveToward(door.Open, near ? 1f : 0f, (float)delta / DoorSeconds);
			door.Leaf.Position = door.Closed + door.Slide * Mathf.SmoothStep(0f, 1f, door.Open);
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
		var turn = Vector3.Zero;
		var thrust = Vector3.Zero;
		if (hasPilot)
		{
			float maxStep = MaxTurnRate * dt;
			turn = new Vector3(
				Mathf.Clamp(input.Turn.X, -maxStep, maxStep),
				Mathf.Clamp(input.Turn.Y, -maxStep, maxStep),
				Mathf.Clamp(input.Turn.Z, -1f, 1f) * RollRate * dt);
			thrust = input.Thrust * Acceleration * (input.Boost ? BoostFactor : 1f);
		}

		Basis = Turned(Basis, turn);
		TurnRate = turn / dt;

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
	public void Correct(Vector3 dPos, Quaternion dRot, Vector3 dVel)
	{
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
	public void SetSimState(Vector3 pos, Basis basis, Vector3 velocity)
	{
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
