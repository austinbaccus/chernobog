using Godot;

namespace Chernobog.Gameplay;

/// <summary>
/// An enemy ship, for now a capsule that wanders slowly about the map. It
/// is blue until it sees the players' ship, which it only does when the
/// ship is close, more or less dead ahead of it, and nothing is in the way;
/// then it turns red and fires torpedoes at the ship. A torpedo from the
/// ship that touches it destroys it. The host moves it and decides what it
/// sees; everyone else draws it where and how the snapshots say.
/// </summary>
public partial class Enemy : Node3D
{
	/// <summary>How close a torpedo must pass to its middle to destroy it.</summary>
	public const float Radius = 4f;
	public const float Length = 14f;
	public const float MinSpeed = 5f, MaxSpeed = 11f;
	/// <summary>How far from the middle of the map they roam.</summary>
	public const float Roam = 650f;
	/// <summary>It sees the ship within this many metres...</summary>
	public const float SightRange = 100f;
	/// <summary>...and within this many degrees of straight ahead, with a clear line to it.</summary>
	public const float SightDegrees = 15f;
	/// <summary>Seconds between its torpedoes while it sees the ship.</summary>
	public const float Reload = 2.5f;
	/// <summary>Seconds it stays red after losing sight of the ship.</summary>
	public const float CoolDown = 3f;

	private static readonly Color Calm = new(0.15f, 0.4f, 1f), Angry = new(1f, 0.12f, 0.1f);

	public int Id { get; set; }
	public Vector3 SimPosition { get; private set; }
	public Vector3 Velocity { get; private set; }
	/// <summary>The way its nose points (it flies nose first).</summary>
	public Vector3 Facing { get; private set; } = Vector3.Forward;

	private Vector3 _prev, _goal;
	private float _speed, _sinceSeen = 99f, _sinceFired = 99f;
	private bool _alert;
	private StandardMaterial3D _paint;
	private OmniLight3D _light;

	/// <summary>It has seen the ship (red) or not (blue).</summary>
	public bool Alert
	{
		get => _alert;
		set
		{
			_alert = value;
			if (_paint == null)
				return;
			var colour = value ? Angry : Calm;
			_paint.AlbedoColor = colour;
			_paint.Emission = colour;
			_light.LightColor = colour;
		}
	}

	public override void _Ready()
	{
		_paint = new StandardMaterial3D { EmissionEnabled = true, EmissionEnergyMultiplier = 0.6f, Roughness = 0.5f };
		AddChild(new MeshInstance3D
		{
			Mesh = new CapsuleMesh { Radius = Radius * 0.75f, Height = Length },
			RotationDegrees = new Vector3(90, 0, 0), // the capsule's long axis along our -Z, the way we fly
			MaterialOverride = _paint,
		});
		_light = new OmniLight3D { LightEnergy = 2f, OmniRange = 30f };
		AddChild(_light);
		Alert = _alert;
	}

	/// <summary>
	/// Host: puts it somewhere, nose toward the goal, and sends it off that
	/// way. Speed 0 parks it there (for tests).
	/// </summary>
	public void Place(Vector3 pos, Vector3 goal, float speed)
	{
		SimPosition = pos;
		_prev = pos;
		Position = pos;
		_goal = goal;
		_speed = speed;
		if (goal.DistanceTo(pos) > 0.01f)
			Facing = (goal - pos).Normalized();
		Velocity = Facing * speed;
		Face();
	}

	private void Face()
	{
		Basis = Basis.LookingAt(Facing, Mathf.Abs(Facing.Y) > 0.99f ? Vector3.Right : Vector3.Up);
	}

	/// <summary>Host: one tick of wandering: ease round toward the goal, and pick a new one on arriving.</summary>
	public void Step(float dt, RandomNumberGenerator rng)
	{
		_prev = SimPosition;
		_sinceSeen += dt;
		_sinceFired += dt;
		if (_speed <= 0f)
			return;
		if (SimPosition.DistanceTo(_goal) < 40f)
			_goal = RandomPlace(rng);
		var want = (_goal - SimPosition).Normalized() * _speed;
		Velocity = Velocity.Lerp(want, 1f - Mathf.Exp(-0.4f * dt));
		SimPosition += Velocity * dt;
		if (Velocity.LengthSquared() > 0.01f)
			Facing = Velocity.Normalized();
	}

	/// <summary>
	/// Host: looks for the ship. True when this is a moment to fire at it.
	/// Sets Alert while it sees the ship and for a little while after.
	/// </summary>
	public bool Watch(Vector3 ship, PhysicsDirectSpaceState3D space)
	{
		var to = ship - SimPosition;
		float far = to.Length();
		bool sees = far <= SightRange && far > 0.01f
			&& Facing.AngleTo(to) <= Mathf.DegToRad(SightDegrees)
			&& space.IntersectRay(new PhysicsRayQueryParameters3D { From = SimPosition, To = ship, CollisionMask = AsteroidField.Layer }).Count == 0;
		if (sees)
			_sinceSeen = 0f;
		bool alert = _sinceSeen < CoolDown;
		if (alert != _alert)
			Alert = alert;
		if (!sees || _sinceFired < Reload)
			return false;
		_sinceFired = 0f;
		return true;
	}

	public static Vector3 RandomPlace(RandomNumberGenerator rng)
	{
		while (true)
		{
			var p = new Vector3(rng.RandfRange(-1, 1), rng.RandfRange(-1, 1), rng.RandfRange(-1, 1));
			if (p.LengthSquared() <= 1f)
				return p * Roam;
		}
	}

	/// <summary>Host: draws it between the last two ticks.</summary>
	public void ShowBetweenTicks(float fraction)
	{
		Position = _prev.Lerp(SimPosition, fraction);
		Face();
	}

	/// <summary>Client: draws it where and how the host's snapshots say it was.</summary>
	public void ShowAt(Vector3 pos, Vector3 velocity, bool alert)
	{
		SimPosition = pos;
		Velocity = velocity;
		Position = pos;
		if (velocity.LengthSquared() > 0.01f)
		{
			Facing = velocity.Normalized();
			Face();
		}
		if (alert != _alert)
			Alert = alert;
	}
}
