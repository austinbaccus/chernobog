using System.Collections.Generic;
using Godot;

namespace Chernobog.Gameplay;

/// <summary>
/// Cubes of random size scattered around the map, each spinning in place.
/// Every machine builds the same field from the seed the host picks, so the
/// field itself never goes over the network. Spin angles come from Time,
/// which the host keeps in step through its snapshots.
/// </summary>
public partial class AsteroidField : Node3D
{
	public const int Count = 450;
	public const float Radius = 900f;
	/// <summary>No rocks this close to the ship's starting point (sized for a ship up to 175 m long).</summary>
	public const float ClearRadius = 110f;
	public const float MinSize = 2f;
	public const float MaxSize = 45f;
	public const uint Layer = 2; // physics layer value of asteroid bodies

	private struct Rock
	{
		public Node3D Node;
		public Vector3 Axis;
		public float Speed;
		public float Phase;
	}

	private readonly List<Rock> _rocks = new();
	private readonly List<(Vector3 Pos, float Size)> _places = new();

	/// <summary>Where every rock is and how big (they spin but never move), for the radar.</summary>
	public IReadOnlyList<(Vector3 Pos, float Size)> Rocks => _places;

	public int Seed { get; private set; }
	public bool Built { get; private set; }
	/// <summary>Seconds the field has been spinning; the host's copy is the true one.</summary>
	public double Time { get; set; }
	/// <summary>A number derived from every rock, to check two machines built the same field.</summary>
	public double Checksum { get; private set; }

	public void Build(int seed)
	{
		if (Built)
			return;
		Built = true;
		Seed = seed;
		var rng = new RandomNumberGenerator { Seed = (ulong)(uint)seed };
		var mesh = new BoxMesh { Size = Vector3.One };
		var materials = new StandardMaterial3D[4];
		for (int m = 0; m < materials.Length; m++)
		{
			float g = 0.35f + 0.12f * m;
			materials[m] = new StandardMaterial3D { AlbedoColor = new Color(g, g * 0.97f, g * 0.93f), Roughness = 0.9f };
		}

		while (_rocks.Count < Count)
		{
			var pos = new Vector3(rng.RandfRange(-1, 1), rng.RandfRange(-1, 1), rng.RandfRange(-1, 1));
			float t = rng.Randf();
			float size = MinSize + t * t * (MaxSize - MinSize); // mostly small, a few huge
			var axis = new Vector3(rng.RandfRange(-1, 1), rng.RandfRange(-1, 1), rng.RandfRange(-1, 1));
			float speed = rng.RandfRange(-0.5f, 0.5f);
			float phase = rng.RandfRange(0, Mathf.Tau);
			int shade = (int)(rng.Randi() % (uint)materials.Length);
			if (pos.LengthSquared() > 1f || axis.LengthSquared() < 0.01f)
				continue; // keep the field round and the axis usable
			pos *= Radius;
			if (pos.Length() < ClearRadius + size)
				continue;

			var body = new StaticBody3D { Position = pos, CollisionLayer = Layer, CollisionMask = 0 };
			body.AddChild(new CollisionShape3D { Shape = new BoxShape3D { Size = Vector3.One * size } });
			body.AddChild(new MeshInstance3D { Mesh = mesh, Scale = Vector3.One * size, MaterialOverride = materials[shade] });
			AddChild(body);
			_rocks.Add(new Rock { Node = body, Axis = axis.Normalized(), Speed = speed, Phase = phase });
			_places.Add((pos, size));
			Checksum += pos.X * 0.001 + pos.Y * 0.002 + pos.Z * 0.003 + size + speed + phase;
		}
		Spin();
	}

	public override void _PhysicsProcess(double delta)
	{
		// The host's clock is the true one; clients set theirs from snapshots (ShowTime).
		if (!Built || !Multiplayer.IsServer())
			return;
		Time += delta;
		Spin();
	}

	/// <summary>Client: shows the field as it was at the host's time t.</summary>
	public void ShowTime(double t)
	{
		Time = t;
		if (Built)
			Spin();
	}

	private void Spin()
	{
		foreach (var r in _rocks)
			r.Node.Basis = new Basis(r.Axis, r.Phase + r.Speed * (float)Time);
	}
}
