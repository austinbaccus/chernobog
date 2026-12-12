using System.Collections.Generic;
using Godot;

namespace Chernobog.Gameplay;

/// <summary>
/// The ship: a flat deck players walk on, with a helm at the front. Players
/// are drawn as children of the ship, in its local space, so they ride along
/// wherever it flies, and "down" on the deck is always the ship's down. (They
/// walk on a still copy of the deck; see World.DeckSpace.) The host flies it from the pilot's input. A client at the helm
/// flies its own copy too (prediction) and is corrected by the host; other
/// clients replay the host's snapshots a moment behind, smoothly.
/// </summary>
public partial class Ship : AnimatableBody3D
{
	public static readonly Vector3 DeckSize = new(8f, 1f, 16f);
	public const float DeckTop = 0.5f;
	/// <summary>Where the pilot's feet go, in ship space. The ship flies toward -Z.</summary>
	public static readonly Vector3 HelmSeat = new(0f, DeckTop, -6f);
	/// <summary>Where the pilot stands after leaving the helm.</summary>
	public static readonly Vector3 HelmExit = new(0f, DeckTop, -4.5f);
	/// <summary>How close (on the deck) a player must be to take the helm.</summary>
	public const float HelmReach = 2.2f;

	public const float Acceleration = 22f;
	public const float BoostFactor = 3f;
	public const float Drag = 0.45f; // top speed is Acceleration / Drag, about 50 m/s
	public const float MaxTurnRate = 2.5f; // radians per second from the mouse
	public const float RollRate = 1.2f;

	public const uint Layer = 1; // physics layer value of the ship's hull

	/// <summary>Players' visuals are added here.</summary>
	public Node3D Players { get; private set; }

	/// <summary>Current velocity (as simulated, or as last reported by the host).</summary>
	public Vector3 Velocity { get; private set; }
	/// <summary>Local pitch, yaw and roll rates in radians per second.</summary>
	public Vector3 TurnRate { get; private set; }
	/// <summary>How many times this copy of the ship has hit an asteroid.</summary>
	public int Bumps { get; private set; }

	public override void _Ready()
	{
		SyncToPhysics = false;
		CollisionLayer = Layer;
		CollisionMask = AsteroidField.Layer;
		BuildHull();
		Players = new Node3D { Name = "Players" };
		AddChild(Players);
	}

	private void BuildHull()
	{
		var deck = new StandardMaterial3D { AlbedoColor = new Color(0.55f, 0.57f, 0.6f), Roughness = 0.8f };
		var trim = new StandardMaterial3D { AlbedoColor = new Color(0.95f, 0.6f, 0.15f) };
		var dark = new StandardMaterial3D { AlbedoColor = new Color(0.18f, 0.19f, 0.22f) };
		var glow = new StandardMaterial3D
		{
			AlbedoColor = new Color(0.3f, 0.8f, 1f),
			EmissionEnabled = true,
			Emission = new Color(0.3f, 0.8f, 1f),
			EmissionEnergyMultiplier = 2f,
		};

		// Deck: the one surface players stand on.
		AddBox(DeckSize, Vector3.Zero, deck, collide: true);
		// Stripes down the edges and an arrow at the bow so you can tell which way is forward.
		AddBox(new Vector3(0.2f, 0.02f, DeckSize.Z), new Vector3(-DeckSize.X / 2 + 0.3f, DeckTop + 0.01f, 0), trim);
		AddBox(new Vector3(0.2f, 0.02f, DeckSize.Z), new Vector3(DeckSize.X / 2 - 0.3f, DeckTop + 0.01f, 0), trim);
		AddBox(new Vector3(DeckSize.X * 0.8f, 0.4f, 0.6f), new Vector3(0, -0.2f, DeckSize.Z / 2), dark); // engine block
		AddBox(new Vector3(DeckSize.X * 0.6f, 0.15f, 0.2f), new Vector3(0, -0.2f, DeckSize.Z / 2 + 0.31f), glow);

		// Helm: a console you can't walk through, and a seat with no collision.
		AddBox(new Vector3(2.4f, 0.8f, 0.6f), new Vector3(0, DeckTop + 0.4f, -7.3f), dark, collide: true);
		AddBox(new Vector3(2.0f, 0.05f, 0.4f), new Vector3(0, DeckTop + 0.82f, -7.25f), glow);
		AddBox(new Vector3(0.9f, 0.45f, 0.9f), new Vector3(0, DeckTop + 0.225f, HelmSeat.Z + 0.1f), trim);
		AddBox(new Vector3(0.9f, 0.9f, 0.15f), new Vector3(0, DeckTop + 0.9f, HelmSeat.Z + 0.5f), trim);
	}

	private readonly List<(Vector3 Size, Vector3 At)> _solidBoxes = new();

	private void AddBox(Vector3 size, Vector3 at, Material material, bool collide = false)
	{
		AddChild(new MeshInstance3D { Mesh = new BoxMesh { Size = size }, Position = at, MaterialOverride = material });
		if (collide)
		{
			AddChild(new CollisionShape3D { Shape = new BoxShape3D { Size = size }, Position = at });
			_solidBoxes.Add((size, at));
		}
	}

	/// <summary>
	/// A still copy of the parts you can stand on or bump into, for players
	/// to walk on in the deck's own physics space.
	/// </summary>
	public StaticBody3D MakeDeckCopy()
	{
		var body = new StaticBody3D { Name = "Deck", CollisionLayer = Layer, CollisionMask = 0 };
		foreach (var (size, at) in _solidBoxes)
			body.AddChild(new CollisionShape3D { Shape = new BoxShape3D { Size = size }, Position = at });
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
