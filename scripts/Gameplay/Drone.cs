using Godot;

namespace Chernobog.Gameplay;

/// <summary>
/// The ship's drone: a small sphere launched from the drone station and
/// flown from there, in the same space as the ship and the asteroids. The
/// host simulates it from the operator's input and sends its place in the
/// snapshots; everyone else draws it where the snapshots say. The operator
/// looks through its camera, turned by their own mouse at once.
/// </summary>
public partial class Drone : Node3D
{
	public const float Radius = 0.6f;
	public const float Acceleration = 28f;
	public const float Drag = 0.8f; // top speed is Acceleration / Drag, 35 m/s
	public const float BoostFactor = 2.5f;
	/// <summary>Where it leaves the ship, in ship space: under the bridge.</summary>
	public static readonly Vector3 LaunchPoint = new(0f, -6f, -20f);

	/// <summary>Where the simulation has it (the node itself is drawn between ticks).</summary>
	public Vector3 SimPosition { get; private set; }
	public Vector3 Velocity { get; private set; }
	public float Yaw { get; private set; }
	public float Pitch { get; private set; }
	public Camera3D Camera { get; private set; }

	private Vector3 _prev;
	private readonly SphereShape3D _shape = new() { Radius = Radius };

	public override void _Ready()
	{
		AddChild(new MeshInstance3D
		{
			Mesh = new SphereMesh { Radius = Radius, Height = Radius * 2 },
			MaterialOverride = new StandardMaterial3D { AlbedoColor = new Color(0.9f, 0.9f, 0.95f), Metallic = 0.4f, Roughness = 0.4f },
		});
		// A lit nose so others can see which way it faces.
		AddChild(new MeshInstance3D
		{
			Mesh = new BoxMesh { Size = new Vector3(0.3f, 0.12f, 0.2f) },
			Position = new Vector3(0, 0, -Radius),
			MaterialOverride = new StandardMaterial3D
			{
				AlbedoColor = new Color(0.2f, 0.9f, 1f),
				EmissionEnabled = true,
				Emission = new Color(0.2f, 0.9f, 1f),
				EmissionEnergyMultiplier = 3f,
			},
		});
		AddChild(new OmniLight3D { LightColor = new Color(0.5f, 0.9f, 1f), LightEnergy = 1.5f, OmniRange = 12f });
		Camera = new Camera3D { Near = 0.05f, Far = 4000f, Fov = 80f };
		AddChild(Camera);
	}

	/// <summary>Puts the drone somewhere outright (launch, or a snapshot).</summary>
	public void Place(Vector3 pos, Vector3 velocity, float yaw, float pitch)
	{
		SimPosition = pos;
		_prev = pos;
		Velocity = velocity;
		Position = pos;
		SetLook(yaw, pitch);
	}

	public void SetLook(float yaw, float pitch)
	{
		Yaw = yaw;
		Pitch = pitch;
		Rotation = new Vector3(pitch, yaw, 0);
	}

	/// <summary>
	/// Host: one tick of flight. The input's look is where the drone points,
	/// its thrust moves it (x right, y up, z back), like the helm's.
	/// With nobody flying it, it coasts to a stop.
	/// </summary>
	public void Step(PlayerInput input, bool flown, float dt, PhysicsDirectSpaceState3D space)
	{
		_prev = SimPosition;
		var v = Velocity;
		if (flown)
		{
			SetLook(input.Yaw, input.Pitch);
			v += Basis * input.Thrust * Acceleration * (input.Boost ? BoostFactor : 1f) * dt;
		}
		v *= Mathf.Exp(-Drag * dt);

		// Asteroids stop it; it passes through the ship.
		var query = new PhysicsShapeQueryParameters3D
		{
			Shape = _shape,
			Transform = new Transform3D(Basis.Identity, SimPosition),
			Motion = v * dt,
			CollisionMask = AsteroidField.Layer,
		};
		float safe = space.CastMotion(query)[0];
		SimPosition += v * dt * safe;
		if (safe < 1f)
		{
			query.Transform = new Transform3D(Basis.Identity, SimPosition + v * dt * 0.05f);
			query.Motion = Vector3.Zero;
			var rest = space.GetRestInfo(query);
			var n = rest.Count > 0 ? rest["normal"].AsVector3() : -v.Normalized();
			v = v.Slide(n) * 0.5f;
			if (safe <= 0f)
				SimPosition += n * 0.2f; // a spinning rock swept over us: back out of it
		}
		Velocity = v;
	}

	/// <summary>Host: draws the drone between the last two ticks.</summary>
	public void ShowBetweenTicks(float fraction) => Position = _prev.Lerp(SimPosition, fraction);

	/// <summary>Client: draws the drone where the host's snapshots say it was.</summary>
	public void ShowAt(Vector3 pos, Vector3 velocity, float yaw, float pitch)
	{
		SimPosition = pos;
		Velocity = velocity;
		Position = pos;
		SetLook(yaw, pitch);
	}
}
