using System.Collections.Generic;
using Godot;

namespace Chernobog.Gameplay;

/// <summary>
/// A player's body: a capsule that walks on the ship's deck. Its physics
/// runs on a copy of the deck that never moves (World.DeckSpace), so how the
/// ship flies can't disturb walking, and positions are in ship space. What
/// you see is a separate visual node on the real ship, which copies the
/// body's position and so rides along as the ship flies.
///
/// The host simulates every body from the inputs players send; the
/// owner also simulates its own body straight away (prediction) and corrects
/// itself when the host's answer disagrees.
/// </summary>
public partial class PlayerCharacter : CharacterBody3D
{
	public const float WalkSpeed = 5f;
	public const float RunSpeed = 8.5f;
	public const float JumpSpeed = 6.5f;
	public const float Gravity = 18f;
	public const float Radius = 0.4f;
	public const float Height = 1.8f;
	public const float EyeHeight = 1.6f;
	public const uint Layer = 4; // physics layer value of player bodies

	public long PeerId { get; set; }
	/// <summary>Where the body is drawn: a node on the ship (the body itself lives in the deck's physics space).</summary>
	public Node3D VisualParent { get; set; }
	public string PlayerName { get; set; } = "";
	public Color Tint { get; set; } = Colors.White;
	public Vector3 SpawnPoint { get; set; }

	public float Yaw { get; private set; }
	public float Pitch { get; private set; }
	/// <summary>Velocity in ship space.</summary>
	public Vector3 LocalVelocity { get; private set; }
	/// <summary>Host: the last input from this player that has been applied.</summary>
	public int LastAppliedSeq { get; set; }
	/// <summary>Host: the newest input received (inputs arrive more than once, for safety).</summary>
	public int LastQueuedSeq { get; set; }
	/// <summary>Host: inputs that arrived and wait for the next tick.</summary>
	public Queue<PlayerInput> Pending { get; } = new();

	public Camera3D Camera { get; private set; }
	/// <summary>Owner on a client: how often, and how far in total, the host's answer moved us.</summary>
	public int Corrections { get; private set; }
	public float CorrectionDistance { get; private set; }

	private Node3D _visual;
	private Node3D _head;
	private bool _isOwn;

	// Owner on a client: where prediction put us after each input not yet confirmed.
	private readonly List<(int Seq, Vector3 Pos)> _history = new();
	private Vector3 _visualOffset;
	// Owner: where the previous physics tick left us, to draw smoothly between ticks.
	private Vector3 _prevStepPos;

	public override void _Ready()
	{
		_isOwn = PeerId == Multiplayer.GetUniqueId();
		CollisionLayer = Layer;
		CollisionMask = Ship.Layer; // walk on the deck; pass through other players
		UpDirection = Vector3.Up;
		FloorSnapLength = 0.3f;
		FloorMaxAngle = Mathf.DegToRad(50);
		// The deck we walk on never moves (see World.DeckSpace), so nothing to follow.
		PlatformFloorLayers = 0;
		PlatformWallLayers = 0;
		PlatformOnLeave = PlatformOnLeaveEnum.DoNothing;
		Position = SpawnPoint;
		_prevStepPos = SpawnPoint;

		AddChild(new CollisionShape3D
		{
			Shape = new CapsuleShape3D { Radius = Radius, Height = Height },
			Position = new Vector3(0, Height / 2, 0),
		});

		_visual = new Node3D { Name = Name };
		VisualParent.AddChild(_visual);
		var body = new MeshInstance3D
		{
			Mesh = new CapsuleMesh { Radius = Radius, Height = Height },
			Position = new Vector3(0, Height / 2, 0),
			MaterialOverride = new StandardMaterial3D { AlbedoColor = Tint },
			Visible = !_isOwn,
			Layers = 1 | Ship.InteriorRenderLayer, // lit by the room lights
		};
		_visual.AddChild(body);
		_head = new Node3D { Position = new Vector3(0, EyeHeight, 0) };
		_visual.AddChild(_head);
		// A visor so others can see which way you face and look.
		_head.AddChild(new MeshInstance3D
		{
			Mesh = new BoxMesh { Size = new Vector3(0.5f, 0.16f, 0.2f) },
			Position = new Vector3(0, 0, -Radius + 0.05f),
			MaterialOverride = new StandardMaterial3D { AlbedoColor = new Color(0.1f, 0.1f, 0.12f), Metallic = 0.6f },
			Visible = !_isOwn,
			Layers = 1 | Ship.InteriorRenderLayer,
		});
		if (!_isOwn)
		{
			_visual.AddChild(new Label3D
			{
				Text = PlayerName,
				Position = new Vector3(0, Height + 0.35f, 0),
				Billboard = BaseMaterial3D.BillboardModeEnum.Enabled,
				Modulate = Colors.White,
				OutlineModulate = Colors.Black,
				FontSize = 40,
				PixelSize = 0.01f,
			});
		}
		else
		{
			Camera = new Camera3D { Current = true, Near = 0.05f, Far = 4000f, Fov = 80f };
			_head.AddChild(Camera);
		}
	}

	/// <summary>
	/// Simulates one tick of walking. The host calls this for every player;
	/// the owner calls it too, to predict. The same input gives the same result.
	/// </summary>
	public void Step(PlayerInput input, float dt)
	{
		_prevStepPos = Position;
		SetLook(input.Yaw, input.Pitch);

		var wish = new Basis(Vector3.Up, Yaw) * new Vector3(input.Move.X, 0, input.Move.Y);
		float speed = input.Run ? RunSpeed : WalkSpeed;
		var v = LocalVelocity;
		bool onFloor = IsOnFloor();
		float accel = (onFloor ? 60f : 12f) * dt;
		var horizontal = new Vector3(v.X, 0, v.Z).MoveToward(wish * speed, accel);
		v.X = horizontal.X;
		v.Z = horizontal.Z;
		if (onFloor && input.Jump)
			v.Y = JumpSpeed;
		else if (!onFloor)
			v.Y -= Gravity * dt;

		Velocity = v;
		MoveAndSlide();
		LocalVelocity = Velocity;

		// Fell out of the ship: back to the spawn point.
		if (Position.Y < -30f || Position.Length() > 200f)
			Respawn(SpawnPoint);
	}

	/// <summary>Puts the body somewhere at rest, such as in the pilot's seat.</summary>
	public void Respawn(Vector3 at)
	{
		Position = at;
		_prevStepPos = at;
		LocalVelocity = Vector3.Zero;
		Velocity = Vector3.Zero;
	}

	public void SetLook(float yaw, float pitch)
	{
		Yaw = yaw;
		Pitch = pitch;
		Rotation = new Vector3(0, yaw, 0);
		_visual.Rotation = Rotation;
		_head.Rotation = new Vector3(pitch, 0, 0);
	}

	// --- Owner on a client ----------------------------------------------------------

	public void RecordPrediction(int seq)
	{
		_history.Add((seq, Position));
		if (_history.Count > 240)
			_history.RemoveAt(0);
	}

	/// <summary>
	/// The host says where we were after input ackSeq. If prediction put us
	/// somewhere else, move by the difference now (and in the inputs still in
	/// flight), and hide the jump by sliding the camera over a moment.
	/// </summary>
	public void Reconcile(int ackSeq, Vector3 serverPos, Vector3 serverVel)
	{
		// Inputs we no longer have (the host is still answering older ones,
		// or we have just left the helm) can't be compared; only a big gap
		// means we're somewhere else entirely.
		int i = _history.FindIndex(h => h.Seq == ackSeq);
		if (i < 0)
		{
			bool older = _history.Count > 0 && ackSeq < _history[0].Seq;
			if (!older && Position.DistanceTo(serverPos) > 1f)
			{
				Corrections++;
				CorrectionDistance += Position.DistanceTo(serverPos);
				Respawn(serverPos);
				_history.Clear();
			}
			return;
		}
		// Keep the acknowledged entry: the next snapshot may acknowledge the same input again.
		_history.RemoveRange(0, i);
		var error = serverPos - _history[0].Pos;
		if (error.LengthSquared() < 0.0001f)
			return;
		Corrections++;
		CorrectionDistance += error.Length();
		Position += error;
		_prevStepPos += error;
		for (int k = 0; k < _history.Count; k++)
			_history[k] = (_history[k].Seq, _history[k].Pos + error);
		if (error.Length() > 0.25f)
			LocalVelocity = serverVel;
		_visualOffset = error.Length() > 3f ? Vector3.Zero : _visualOffset - error;
	}

	public void ClearPrediction() => _history.Clear();

	// --- Everyone else on a client ----------------------------------------------------

	/// <summary>Places someone else's body where the host's snapshots say it was.</summary>
	public void ShowAt(Vector3 pos, float yaw, float pitch)
	{
		Position = pos;
		SetLook(yaw, pitch);
	}

	public override void _ExitTree()
	{
		_visual?.QueueFree();
	}

	public override void _Process(double delta)
	{
		if (!_isOwn)
		{
			_visual.Position = Position;
			return;
		}
		float fade = 1f - Mathf.Exp(-15f * (float)delta);
		_visualOffset = _visualOffset.Lerp(Vector3.Zero, fade);
		// Physics moves us 60 times a second; draw part way from the last
		// tick's place so walking looks smooth on faster screens.
		float f = (float)Engine.GetPhysicsInterpolationFraction();
		var between = (_prevStepPos - Position) * (1f - f);
		_visual.Position = Position + _visualOffset + between;
	}
}
