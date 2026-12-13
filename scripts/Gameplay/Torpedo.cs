using Godot;

namespace Chernobog.Gameplay;

/// <summary>
/// A torpedo: a cylinder that flies straight ahead and explodes when it
/// touches an asteroid or after ten seconds. Ours come from the weapons
/// station; an enemy ship's (a negative Id) also go off against our hull. The host
/// flies it and says when and where it went off; everyone else draws it
/// where the snapshots say.
/// </summary>
public partial class Torpedo : Node3D
{
	/// <summary>How fast it leaves the ship, on top of the ship's own speed.</summary>
	public const float Speed = 90f;
	public const float Life = 10f;
	public const float Length = 2.4f;
	public const string LaunchSoundPath = "res://assets/audio/torpedo_launch.wav";
	/// <summary>Where it leaves the ship, in ship space: under the nose.</summary>
	public static readonly Vector3 LaunchPoint = new(0f, -1.2f, -27f);

	public int Id { get; set; }
	/// <summary>Fired at us by an enemy ship, not by us.</summary>
	public bool Hostile => Id < 0;
	/// <summary>Host: it went off against our ship's hull.</summary>
	public bool HitShip { get; private set; }
	public Vector3 SimPosition { get; private set; }
	public Vector3 Velocity { get; private set; }
	public float Age { get; private set; }
	/// <summary>Where the simulation had it a tick ago (it flew from there to SimPosition).</summary>
	public Vector3 PrevPosition => _prev;

	private Vector3 _prev;

	public override void _Ready()
	{
		AddChild(new MeshInstance3D
		{
			Mesh = new CylinderMesh { TopRadius = 0.25f, BottomRadius = 0.25f, Height = Length },
			RotationDegrees = new Vector3(90, 0, 0), // the cylinder's axis along our -Z, the way we fly
			MaterialOverride = new StandardMaterial3D { AlbedoColor = Hostile ? new Color(0.2f, 0.22f, 0.3f) : new Color(0.75f, 0.2f, 0.15f), Metallic = 0.5f, Roughness = 0.4f },
		});
		AddChild(new OmniLight3D
		{
			Position = new Vector3(0, 0, Length / 2 + 0.3f),
			LightColor = Hostile ? new Color(1f, 0.15f, 0.1f) : new Color(1f, 0.6f, 0.25f),
			LightEnergy = 3f,
			OmniRange = 10f,
		});
		// The launch: heard from the ship as it leaves the nose.
		AddChild(new AudioStreamPlayer3D { Stream = GD.Load<AudioStream>(LaunchSoundPath), UnitSize = 25f, MaxDistance = 400f, Autoplay = true });
	}

	public void Place(Vector3 pos, Vector3 velocity)
	{
		SimPosition = pos;
		_prev = pos;
		Velocity = velocity;
		Position = pos;
		Face();
	}

	private void Face()
	{
		if (Velocity.LengthSquared() < 0.01f)
			return;
		var dir = Velocity.Normalized();
		Basis = Basis.LookingAt(dir, Mathf.Abs(dir.Y) > 0.99f ? Vector3.Right : Vector3.Up);
	}

	/// <summary>Host: one tick of flight. True when it goes off, at <paramref name="at"/>.</summary>
	public bool Step(float dt, PhysicsDirectSpaceState3D space, out Vector3 at)
	{
		_prev = SimPosition;
		Age += dt;
		var to = SimPosition + Velocity * dt;
		var hit = space.IntersectRay(new PhysicsRayQueryParameters3D { From = SimPosition, To = to, CollisionMask = AsteroidField.Layer | (Hostile ? Ship.Layer : 0) });
		if (hit.Count > 0)
		{
			HitShip = hit["collider"].AsGodotObject() is Ship;
			at = hit["position"].AsVector3();
			SimPosition = at;
			return true;
		}
		SimPosition = to;
		at = to;
		return Age >= Life;
	}

	/// <summary>Host: draws the torpedo between the last two ticks.</summary>
	public void ShowBetweenTicks(float fraction) => Position = _prev.Lerp(SimPosition, fraction);

	/// <summary>Client: draws the torpedo where the host's snapshots say it was.</summary>
	public void ShowAt(Vector3 pos, Vector3 velocity)
	{
		SimPosition = pos;
		Velocity = velocity;
		Position = pos;
		Face();
	}
}

/// <summary>A torpedo going off: a fireball that swells and fades, a flash of light and a bang.</summary>
public partial class Explosion : Node3D
{
	public const string SoundPath = "res://assets/audio/explosion.wav";
	private const float Seconds = 0.9f;
	private const float StartRadius = 1.5f, EndRadius = 16f;

	private MeshInstance3D _ball;
	private StandardMaterial3D _fire;
	private OmniLight3D _flash;
	private float _age;

	public override void _Ready()
	{
		_fire = new StandardMaterial3D
		{
			ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
			Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
			AlbedoColor = new Color(1f, 0.75f, 0.35f),
			CullMode = BaseMaterial3D.CullModeEnum.Disabled,
		};
		_ball = new MeshInstance3D { Mesh = new SphereMesh { Radius = 1f, Height = 2f }, MaterialOverride = _fire };
		AddChild(_ball);
		_flash = new OmniLight3D { LightColor = new Color(1f, 0.7f, 0.4f), LightEnergy = 12f, OmniRange = 120f };
		AddChild(_flash);
		AddChild(new AudioStreamPlayer3D
		{
			Stream = GD.Load<AudioStream>(SoundPath),
			UnitSize = 80f,
			MaxDistance = 2500f,
			Autoplay = true,
		});
	}

	public override void _Process(double delta)
	{
		_age += (float)delta;
		float t = Mathf.Clamp(_age / Seconds, 0f, 1f);
		_ball.Scale = Vector3.One * Mathf.Lerp(StartRadius, EndRadius, 1f - (1f - t) * (1f - t));
		_fire.AlbedoColor = new Color(1f, Mathf.Lerp(0.8f, 0.3f, t), Mathf.Lerp(0.4f, 0.1f, t), 1f - t);
		_flash.LightEnergy = 12f * (1f - t);
		_ball.Visible = t < 1f;
		if (_age > 2.2f) // long enough for the bang to finish
			QueueFree();
	}
}
