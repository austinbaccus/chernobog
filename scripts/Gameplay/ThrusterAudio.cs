using Godot;

namespace Chernobog.Gameplay;

/// <summary>
/// The engines' sound, heard everywhere aboard: a low rumble that swells and
/// rises in pitch with thrust, and a hiss on top when boosting. Thrust is
/// worked out from how the ship's velocity changes (less the drag), so every
/// player hears it the same whether they fly, host or watch the replay.
/// </summary>
public partial class ThrusterAudio : Node
{
	public const string RumblePath = "res://assets/audio/thruster_rumble.wav";
	public const string HissPath = "res://assets/audio/thruster_hiss.wav";

	private const float IdleDb = -26f;   // engines ticking over
	private const float FullDb = -4f;    // full thrust
	private const float SilentDb = -60f;

	private Ship _ship;
	private AudioStreamPlayer _rumble, _hiss;
	private Vector3 _lastVel;
	private bool _hasLast;
	private float _thrust;  // 0 idle, 1 full thrust, BoostFactor when boosting
	private float _turn;

	/// <summary>Decibels added to the engines' sound: negative while this player's view is away from the ship, flying the drone.</summary>
	public float Gain { get; set; }

	/// <summary>Smoothed thrust, as a fraction of normal full thrust (above 1 when boosting).</summary>
	public float Thrust => _thrust;

	public override void _Ready()
	{
		_ship = GetParent<Ship>();
		_rumble = Loop(RumblePath, IdleDb);
		_hiss = Loop(HissPath, SilentDb);
	}

	private AudioStreamPlayer Loop(string path, float db)
	{
		var player = new AudioStreamPlayer { Stream = GD.Load<AudioStream>(path), VolumeDb = db, Autoplay = true };
		AddChild(player);
		return player;
	}

	public override void _PhysicsProcess(double delta)
	{
		float dt = (float)delta;
		var v = _ship.Velocity;
		float target = 0f;
		if (_hasLast)
		{
			// Thrust = change of velocity plus what drag took away, over the ship's normal acceleration.
			var accel = (v - _lastVel) / dt + v * Ship.Drag;
			target = Mathf.Clamp(accel.Length() / Mathf.Max(_ship.Acceleration * Mathf.Max(_ship.Power, 0.2f), 0.01f), 0f, _ship.BoostFactor);
			if (accel.Length() < 0.5f)
				target = 0f; // rounding noise while coasting
		}
		_lastVel = v;
		_hasLast = true;
		// Rise quickly, fall a bit slower, like engines spooling down.
		float rate = target > _thrust ? 6f : 3f;
		_thrust = Mathf.Lerp(_thrust, target, 1f - Mathf.Exp(-rate * dt));
		// Turning hard counts as about half thrust.
		float turning = Mathf.Min(_ship.TurnRate.Length() / Mathf.Max(_ship.MaxTurnRate, 0.01f), 1f);
		_turn = Mathf.Lerp(_turn, turning, 1f - Mathf.Exp(-4f * dt));

		float level = Mathf.Clamp(Mathf.Max(_thrust, _turn * 0.5f), 0f, 1f);
		_rumble.VolumeDb = Mathf.Lerp(IdleDb, FullDb, Mathf.Sqrt(level)) + Gain;
		_rumble.PitchScale = 0.75f + 0.35f * level + 0.1f * Mathf.Clamp(_thrust - 1f, 0f, 2f);
		float boost = Mathf.Clamp(_thrust - 1.05f, 0f, 1f);
		_hiss.VolumeDb = boost > 0.01f ? Mathf.Lerp(-30f, -8f, boost) + Gain : SilentDb;
		_hiss.PitchScale = 0.9f + 0.2f * boost;
	}
}
