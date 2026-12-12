using Godot;

namespace Chernobog.Gameplay;

/// <summary>
/// The ship: a flat deck players walk on, with a helm at the front. Player
/// characters are children of the ship and live in its local space, so they
/// ride along wherever it flies, and "down" on the deck is always the ship's
/// down. The host flies it from the pilot's input; clients only show where
/// the host says it is.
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

	/// <summary>Players are added here.</summary>
	public Node3D Players { get; private set; }

	/// <summary>Host: current velocity. Clients: last value from the host.</summary>
	public Vector3 Velocity { get; private set; }
	/// <summary>Local pitch, yaw and roll rates in radians per second.</summary>
	public Vector3 TurnRate { get; private set; }

	// Client-side smoothing between snapshots.
	private Vector3 _snapPos;
	private Quaternion _snapRot = Quaternion.Identity;
	private double _snapAge;
	private bool _hasSnap;
	private Vector3 _posError;
	private Quaternion _rotError = Quaternion.Identity;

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

	private void AddBox(Vector3 size, Vector3 at, Material material, bool collide = false)
	{
		AddChild(new MeshInstance3D { Mesh = new BoxMesh { Size = size }, Position = at, MaterialOverride = material });
		if (collide)
			AddChild(new CollisionShape3D { Shape = new BoxShape3D { Size = size }, Position = at });
	}

	/// <summary>Host only: flies one physics tick from the pilot's input.</summary>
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
		var motion = v * dt;
		var hit = MoveAndCollide(motion);
		if (hit != null)
		{
			// Bump off asteroids: lose most of the speed into the rock and slide along it.
			var n = hit.GetNormal();
			v = v.Slide(n) * 0.6f;
			MoveAndCollide(hit.GetRemainder().Slide(n));
		}
		Velocity = v;
	}

	private static Basis Turned(Basis b, Vector3 turn)
	{
		// Turn about the ship's own axes: mouse up = nose up, mouse right = turn right, Q = roll left.
		return (b * new Basis(Vector3.Right, turn.X) * new Basis(Vector3.Up, turn.Y) * new Basis(Vector3.Back, turn.Z)).Orthonormalized();
	}

	/// <summary>Client only: the host's latest view of the ship.</summary>
	public void ApplySnapshot(Vector3 pos, Quaternion rot, Vector3 vel, Vector3 turnRate)
	{
		if (_hasSnap)
		{
			// Keep showing where we were and fade the difference out, instead of jumping.
			_posError = Position - pos;
			_rotError = (rot.Inverse() * Basis.GetRotationQuaternion()).Normalized();
			if (_posError.Length() > 20f)
				_posError = Vector3.Zero;
		}
		_snapPos = pos;
		_snapRot = rot;
		_snapAge = 0;
		Velocity = vel;
		TurnRate = turnRate;
		_hasSnap = true;
	}

	public override void _Process(double delta)
	{
		if (Multiplayer.IsServer() || !_hasSnap)
			return;
		// Carry on along the last known course until the next snapshot arrives.
		_snapAge = Mathf.Min(_snapAge + delta, 0.25);
		float age = (float)_snapAge;
		float fade = 1f - Mathf.Exp(-12f * (float)delta);
		_posError = _posError.Lerp(Vector3.Zero, fade);
		_rotError = _rotError.Slerp(Quaternion.Identity, fade);
		var predicted = Turned(new Basis(_snapRot), TurnRate * age);
		Basis = new Basis((predicted.GetRotationQuaternion() * _rotError).Normalized());
		Position = _snapPos + Velocity * age + _posError;
	}
}
