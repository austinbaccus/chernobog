using System.Collections.Generic;
using Godot;

namespace Chernobog.Gameplay;

/// <summary>
/// The ship: a 175 m submarine-shaped hull with three decks and two bridges,
/// modelled in Blender (assets/blender) and loaded from ship.glb. Players are
/// drawn as children of the ship, in its local space, so they ride along
/// wherever it flies, and "down" aboard is always the ship's down. (They walk
/// on a still copy of the interior; see World.DeckSpace.) The host flies it
/// from the pilot's input. A client at the helm flies its own copy too
/// (prediction) and is corrected by the host; other clients replay the host's
/// snapshots a moment behind, smoothly.
/// </summary>
public partial class Ship : AnimatableBody3D
{
	public const string ModelPath = "res://assets/models/ship/ship.glb";

	// Places aboard, in ship space (the ship flies toward -Z, +Y is up).
	// They mirror assets/blender/build_ship.py, where Blender's (x, y, z) is (x, z, -y) here.
	/// <summary>Floor of the upper bridge, in the tower.</summary>
	public const float BridgeFloor = 14.05f;
	/// <summary>Where the pilot's feet go: the helm chair in the cockpit at the front of the upper bridge.</summary>
	public static readonly Vector3 HelmSeat = new(0f, BridgeFloor, -3.5f);
	/// <summary>Where the pilot stands after leaving the helm: just behind the cockpit, on the bridge.</summary>
	public static readonly Vector3 HelmExit = new(0f, BridgeFloor, -1.9f);
	/// <summary>How close (on the floor) a player must be to take the helm.</summary>
	public const float HelmReach = 2.2f;

	/// <summary>Players start on the upper bridge, in two rows behind the tactical console.</summary>
	public static Vector3 SpawnPoint(int index) =>
		new((index % 4 - 1.5f) * 0.9f, BridgeFloor, 6.6f + (index / 4 % 2) * 0.7f);

	public static bool OnUpperBridge(Vector3 p) =>
		p.Y > BridgeFloor - 0.3f && p.Y < BridgeFloor + 0.7f && Mathf.Abs(p.X) < 2.5f && p.Z > -6.0f && p.Z < 21.2f;

	/// <summary>
	/// Every ladder, as the places you stand at each level, bottom to top.
	/// Using a ladder moves you from one of these to the next.
	/// </summary>
	public static readonly Vector3[][] Ladders =
	{
		// Main shaft: lower bridge, Deck 3, Deck 2, Deck 1, upper bridge.
		new Vector3[] { new(0, -10.85f, 9.2f), new(0, -2f, 9.2f), new(0, 1.5f, 9.2f), new(0, 5f, 9.2f), new(0, BridgeFloor, 9.2f) },
		// Lower bridge to the torpedo magazine on Deck 3.
		new Vector3[] { new(0, -10.85f, 3.65f), new(0, -2f, 3.65f) },
		// Reactor gallery (Deck 1) to the back of the upper bridge.
		new Vector3[] { new(0, 5f, 19.7f), new(0, BridgeFloor + 0.3f, 19.7f) },
		// Reactor room floor (Deck 2) to its gallery.
		new Vector3[] { new(4.5f, 1.5f, 21.8f), new(4.5f, 5f, 20.3f) },
		// Torpedo bay: floor, Deck 3 gantry, Deck 1 catwalk.
		new Vector3[] { new(1.3f, -7.3f, -13.4f), new(0.45f, -2f, -13.4f), new(0.2f, 5f, -13.4f) },
		// Forward hall (Deck 2) to the forward landing (Deck 1).
		new Vector3[] { new(0, 1.5f, -61.3f), new(0, 5f, -60.2f) },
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

		// What asteroids hit: the outer shell, as three convex pieces.
		foreach (var part in new[] { "Ext_Hull", "Ext_Sail", "Ext_LowerBridgeGondola" })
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
				_interior.Add((shape.Shape, at));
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
	/// plain colours so rooms read, and hang a light in every room.
	/// </summary>
	private void Dress(Node3D model)
	{
		var shell = new StandardMaterial3D { AlbedoColor = new Color(0.3f, 0.33f, 0.37f), Roughness = 0.65f, Metallic = 0.3f };
		var floor = new StandardMaterial3D { AlbedoColor = new Color(0.3f, 0.32f, 0.35f), Roughness = 0.85f };
		var wall = new StandardMaterial3D { AlbedoColor = new Color(0.66f, 0.68f, 0.7f), Roughness = 0.9f };
		var frame = new StandardMaterial3D { AlbedoColor = new Color(0.85f, 0.55f, 0.15f), Roughness = 0.7f };
		var prop = new StandardMaterial3D { AlbedoColor = new Color(0.42f, 0.47f, 0.55f), Roughness = 0.7f };
		var rung = new StandardMaterial3D { AlbedoColor = new Color(0.9f, 0.8f, 0.2f), Roughness = 0.6f };

		foreach (var node in model.FindChildren("*", "MeshInstance3D", true, false))
		{
			var mesh = (MeshInstance3D)node;
			if (mesh.Mesh == null)
				continue;
			string name = mesh.Name;
			bool outside = HasAncestor(mesh, "Ship_Exterior", model);
			if (!outside)
				mesh.Layers |= InteriorRenderLayer;
			if (mesh.Mesh.SurfaceGetMaterial(0) is BaseMaterial3D { Transparency: not BaseMaterial3D.TransparencyEnum.Disabled })
				continue; // glass keeps the material it was exported with
			bool isDoor = HasAncestor(mesh, "Ship_Doors", model);
			if (isDoor && name.Contains("_Leaf"))
			{
				// Doors don't open yet and have no collision: leave the doorways open.
				mesh.Visible = false;
				continue;
			}
			mesh.MaterialOverride =
				outside ? shell
				: isDoor ? frame
				: name.StartsWith("Ladder_") ? rung
				: name.EndsWith("_Floor") || name.StartsWith("Stairs_") ? floor
				: name.EndsWith("_Walls") || name.EndsWith("_Ceiling") || name.EndsWith("_Frame") ? wall
				: prop;

			if (!name.EndsWith("_Floor"))
				continue;
			// A row of lights down the long side of the room, one every 9 m or so.
			var box = RelativeTo(mesh, model) * mesh.GetAabb();
			bool alongZ = box.Size.Z >= box.Size.X;
			float length = alongZ ? box.Size.Z : box.Size.X, width = alongZ ? box.Size.X : box.Size.Z;
			int count = Mathf.Max(1, Mathf.CeilToInt(length / 9f));
			// Tall rooms (the torpedo bay, the reactor room) get another row every 5 m up.
			float height = 3.3f;
			if (model.FindChild(name[..^"_Floor".Length] + "_Walls", true, false) is MeshInstance3D walls)
				height = (RelativeTo(walls, model) * walls.GetAabb()).End.Y - box.End.Y;
			for (float up = 2.5f; up < Mathf.Max(height - 0.5f, 2.6f); up += 5f)
			{
				for (int i = 0; i < count; i++)
				{
					float along = (i + 0.5f) / count * length;
					var at = box.Position + (alongZ ? new Vector3(box.Size.X / 2, 0, along) : new Vector3(along, 0, box.Size.Z / 2));
					model.AddChild(new OmniLight3D
					{
						Position = new Vector3(at.X, box.End.Y + up, at.Z),
						OmniRange = Mathf.Clamp(Mathf.Max(width, length / count) * 0.9f, 5f, 12f),
						LightEnergy = 0.9f,
						LightColor = new Color(1f, 0.96f, 0.88f),
						LightCullMask = InteriorRenderLayer,
					});
				}
			}
		}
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
