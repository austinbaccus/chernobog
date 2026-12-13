using Godot;

namespace Chernobog.Gameplay;

/// <summary>
/// One physics tick of a player's controls. Clients send one per tick to the
/// host, which simulates them; the owning client simulates the same input
/// right away so movement feels instant.
/// </summary>
public struct PlayerInput
{
	/// <summary>Counts up by one each tick so the host can say which input it last applied.</summary>
	public int Seq;
	/// <summary>Walking: x = right, y = back (so W is y = -1), length at most 1.</summary>
	public Vector2 Move;
	public bool Jump;
	public bool Run;
	/// <summary>Where the player looks, in radians, relative to the ship.</summary>
	public float Yaw;
	public float Pitch;

	/// <summary>Piloting: x = right, y = up, z = back (forward is z = -1).</summary>
	public Vector3 Thrust;
	/// <summary>Piloting: pitch, yaw and roll to turn the ship by this tick, in radians.</summary>
	public Vector3 Turn;
	public bool Boost;
	/// <summary>Flying the drone: Yaw and Pitch are where the drone points, Thrust moves it.</summary>
	public bool Drone;

	public const int JumpBit = 1, RunBit = 2, BoostBit = 4, DroneBit = 8;

	public int Flags => (Jump ? JumpBit : 0) | (Run ? RunBit : 0) | (Boost ? BoostBit : 0) | (Drone ? DroneBit : 0);

	public static PlayerInput From(int seq, Vector2 move, int flags, float yaw, float pitch, Vector3 thrust, Vector3 turn)
	{
		return new PlayerInput
		{
			Seq = seq,
			Move = move.LimitLength(1f),
			Jump = (flags & JumpBit) != 0,
			Run = (flags & RunBit) != 0,
			Boost = (flags & BoostBit) != 0,
			Drone = (flags & DroneBit) != 0,
			Yaw = yaw,
			Pitch = Mathf.Clamp(pitch, -1.5f, 1.5f),
			Thrust = thrust.LimitLength(1f),
			Turn = turn,
		};
	}
}
