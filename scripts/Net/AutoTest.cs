using System.Linq;
using Chernobog.Gameplay;
using Godot;

namespace Chernobog.Net;

/// <summary>
/// Scripted end-to-end check of hosting, joining and playing, run as
/// separate processes on one machine:
///   Godot --headless -- --autotest=host --expect=2
///   Godot --headless -- --autotest=join
///   Godot --headless -- --autotest=reject --fake-version=0.0.0
/// The joining player walks to the helm, takes it and flies the ship; the
/// host checks its own body stayed on the moving deck. With more joiners,
/// the ones who don't get the helm check they rode along.
/// Add --screenshot=/abs/path.png [--shot-at=seconds] to save the window
/// (not with --headless); --autotest=menu only takes the screenshot, and
/// --stay keeps the process running after its check.
/// Each prints "AUTOTEST &lt;role&gt; PASS" or "... FAIL: reason" and exits 0 or 1.
/// </summary>
public partial class AutoTest : Node
{
	public string Role = "";

	private const double TimeoutSeconds = 60.0;

	private int _expect = 2;
	private string _address = "127.0.0.1";
	private double _elapsed;
	private bool _started;
	private bool _moveSent;
	private bool _done;
	private string _shotPath = "";
	private double _shotAt = 3.0;
	private bool _stay;
	private bool _hostFlies;
	private bool _maneuver;
	private float _minY = 99, _maxY = -99;
	private double _flightStart = -1;
	private const double ManeuverSeconds = 12;
	private Vector3 _lastShipVel;
	private bool _hasLastVel;
	private double _accSq, _accMax;
	private int _accFrames, _jolts;
	private const float FlightDistance = 200f;
	private Vector3 _lastShipPos;
	private bool _hasLastShip;
	private double _devSq, _devMax;
	private int _devFrames;

	public override void _Ready()
	{
		foreach (var arg in OS.GetCmdlineUserArgs())
		{
			if (arg.StartsWith("--expect="))
				_expect = int.Parse(arg.Split('=', 2)[1]);
			else if (arg.StartsWith("--address="))
				_address = arg.Split('=', 2)[1];
			else if (arg == "--stay")
				_stay = true;
			else if (arg == "--host-flies")
				_hostFlies = true;
			else if (arg == "--maneuver")
				_maneuver = true;
			else if (arg.StartsWith("--screenshot="))
				_shotPath = arg.Split('=', 2)[1];
			else if (arg.StartsWith("--shot-at="))
				_shotAt = double.Parse(arg.Split('=', 2)[1], System.Globalization.CultureInfo.InvariantCulture);
		}
		ProcessPriority = 1000; // measure after the world has placed everything for this frame
		Engine.MaxFps = 144; // frame pacing like a real monitor, for the smoothness numbers
		CallDeferred(MethodName.Begin);
	}

	private void Begin()
	{
		if (Role == "menu")
			return;
		var net = Network.Instance;
		string err = Role == "host" ? net.Host("Host") : net.Join(_address, Role == "join" ? "Client" : "Stale");
		if (err != "")
			Finish(false, err);
		else if (Role == "host")
			GetTree().ChangeSceneToFile("res://scenes/Lobby.tscn");
	}

	public override void _Process(double delta)
	{
		_elapsed += delta;
		if (_shotPath != "" && _elapsed >= _shotAt)
		{
			GetViewport().GetTexture().GetImage().SavePng(_shotPath);
			GD.Print("Saved screenshot to " + _shotPath);
			_shotPath = "";
			if (Role == "menu")
				GetTree().Quit();
		}
		if (_done || Role == "menu")
			return;
		if (_elapsed > TimeoutSeconds)
		{
			Finish(false, "timed out");
			return;
		}
		var net = Network.Instance;
		var scene = GetTree().CurrentScene;
		switch (Role)
		{
			case "host":
				if (!_started && net.Players.Count >= _expect)
				{
					_started = true;
					net.StartGame();
				}
				if (scene is World hostWorld && hostWorld.Field.Built && hostWorld.CharacterOf(1) is { } mine)
				{
					if (_hostFlies)
					{
						if (Fly(hostWorld, mine))
							Finish(true, $"flew the ship {hostWorld.Ship.Position.Length():0} m; players={net.Players.Count}; field={hostWorld.Field.Checksum:F3}");
						break;
					}
					if (hostWorld.PilotId == 0 || hostWorld.PilotId == 1)
						break;
					if (_flightStart < 0)
						_flightStart = _elapsed;
					_minY = Mathf.Min(_minY, mine.Position.Y); _maxY = Mathf.Max(_maxY, mine.Position.Y);
					bool flownEnough = _maneuver ? _elapsed - _flightStart > ManeuverSeconds - 0.5 : hostWorld.Ship.Position.Length() >= FlightDistance;
					if (!flownEnough)
						break;
					// The ship flew off with us aboard: we should still be standing on the deck.
					if (!OnDeck(mine))
						Finish(false, $"host fell off the moving deck (at {mine.Position})");
					else
						Finish(true, $"client flew the ship {hostWorld.Ship.Position.Length():0} m with the host aboard; players={net.Players.Count}; field={hostWorld.Field.Checksum:F3}");
				}
				break;

			case "join":
				if (scene is World world && world.Field.Built)
				{
					var me = world.CharacterOf(Multiplayer.GetUniqueId());
					var host = world.CharacterOf(1);
					if (me == null || world.CharacterCount < _expect)
						break;
					if (host == null || host.PlayerName != "Host")
					{
						Finish(false, $"spawn data missing (host='{host?.PlayerName}')");
						break;
					}
					Measure(world, me, delta);
					if (_hostFlies || (world.PilotId != 0 && world.PilotId != me.PeerId))
					{
						// Someone else flies: ride along, walking about the deck, and stay on it.
						world.BotControl = true;
						float t = (float)_elapsed * 0.8f;
						var goal = new Vector2(2.5f * Mathf.Cos(t), 2f + 2.5f * Mathf.Sin(t)); // a loop around the middle of the deck
						world.BotMove = (goal - new Vector2(me.Position.X, me.Position.Z)).LimitLength(1f);
						if (_flightStart < 0)
							_flightStart = _elapsed;
						if (_maneuver ? _elapsed - _flightStart > ManeuverSeconds + 3 : world.Ship.Position.Length() > FlightDistance)
						{
							if (OnDeck(me))
								Finish(true, $"rode the ship {world.Ship.Position.Length():0} m on the deck; {Smoothness(world, me)}; field={world.Field.Checksum:F3}");
							else
								Finish(false, $"fell off the moving deck (at {me.Position})");
						}
						break;
					}
					if (Fly(world, me))
						Finish(true, $"walked to the helm and flew the ship {world.Ship.Position.Length():0} m; {Smoothness(world, me)}; field={world.Field.Checksum:F3}");
				}
				break;

			case "reject":
				if (net.LastEndReason.Contains("Version mismatch"))
					Finish(true, net.LastEndReason);
				else if (net.Players.ContainsKey(Multiplayer.GetUniqueId()))
					Finish(false, "a mismatched version was let in");
				break;
		}
	}

	/// <summary>Walks to the helm, takes it and flies a gentle curve. True once far enough.</summary>
	private bool Fly(World world, PlayerCharacter me)
	{
		world.BotControl = true;
		if (world.PilotId != me.PeerId)
		{
			var d = Ship.HelmSeat - me.Position;
			var flat = new Vector2(d.X, d.Z);
			bool near = flat.Length() < 1.2f;
			world.BotMove = near ? Vector2.Zero : flat.Normalized(); // we face forward, so this is a walk toward the helm
			if (near && !_moveSent)
			{
				_moveSent = true;
				world.RequestHelmToggle();
			}
			return false;
		}
		world.BotMove = Vector2.Zero;
		if (!_maneuver)
		{
			// Zigzag: swing the nose one way, then the other, strafing against
			// the turn, so the ship's course keeps changing.
			bool left = ((int)(_elapsed / 1.2)) % 2 == 0;
			world.BotThrust = new Vector3(left ? 0.6f : -0.6f, 0, -1);
			world.BotTurn = new Vector3(0, left ? 0.02f : -0.02f, 0);
			return world.Ship.Position.Length() > FlightDistance;
		}
		// Keep changing direction: forward, back, sideways, up, with turns that flip.
		if (_flightStart < 0)
			_flightStart = _elapsed;
		double t = _elapsed - _flightStart;
		int phase = (int)(t / 1.5) % 5;
		world.BotThrust = phase switch
		{
			0 => new Vector3(0, 0, -1),
			1 => new Vector3(0, 0, 1),
			2 => new Vector3(1, 0, -0.3f),
			3 => new Vector3(-1, 0.5f, 0),
			_ => new Vector3(0, -1, -1),
		};
		float sign = ((int)(t / 1.1) % 2 == 0) ? 1f : -1f;
		world.BotTurn = new Vector3(0.004f * -sign, 0.008f * sign, 0);
		return t > ManeuverSeconds;
	}

	private static bool OnDeck(PlayerCharacter c)
	{
		var p = c.Position;
		return Mathf.Abs(p.Y - Ship.DeckTop) < 0.3f && Mathf.Abs(p.X) < 4f && Mathf.Abs(p.Z) < 8f;
	}

	/// <summary>
	/// Client: how evenly the ship moves on screen. Each frame's step should
	/// match the ship's speed; rubberbanding shows up as frames that jump
	/// ahead or stall.
	/// </summary>
	private void Measure(World world, PlayerCharacter me, double delta)
	{
		var pos = world.Ship.GlobalPosition;
		var vel = world.Ship.Velocity;
		float speed = vel.Length();
		if (_hasLastShip && speed > 10f && delta > 0)
		{
			// Compare the whole step (direction too) with the ship's velocity,
			// so being pulled sideways or back counts, not only speed changes.
			var step = (pos - _lastShipPos) / (float)delta;
			double dev = (step - vel).Length() / speed;
			_devSq += dev * dev;
			_devMax = System.Math.Max(_devMax, System.Math.Abs(dev));
			_devFrames++;
		}
		// Any direction: the on-screen acceleration from frame to frame. The
		// ship can't really accelerate faster than about 70 m/s², so frames
		// above 100 m/s² are jolts (rubberbanding).
		if (_hasLastShip && delta > 0)
		{
			var frameVel = (pos - _lastShipPos) / (float)delta;
			if (_hasLastVel)
			{
				double acc = (frameVel - _lastShipVel).Length() / delta;
				_accSq += acc * acc;
				_accMax = System.Math.Max(_accMax, acc);
				_accFrames++;
				if (acc > 100)
					_jolts++;
			}
			_lastShipVel = frameVel;
			_hasLastVel = true;
		}
		_lastShipPos = pos;
		_hasLastShip = true;
	}

	private string Smoothness(World world, PlayerCharacter me)
	{
		double rms = _devFrames == 0 ? 0 : System.Math.Sqrt(_devSq / _devFrames);
		double accRms = _accFrames == 0 ? 0 : System.Math.Sqrt(_accSq / _accFrames);
		return $"on-screen accel rms={accRms:0} m/s² max={_accMax:0}, jolts={_jolts}/{_accFrames} frames; ship speed wobble rms={rms * 100:0.0}% max={_devMax * 100:0}% over {_devFrames} frames; own corrections={me.Corrections} total={me.CorrectionDistance:0.00} m; ship corrections={world.ShipCorrections}; asteroid bumps={world.Ship.Bumps}; extrapolated frames={world.ExtrapolatedFrames}; replay delay={world.InterpDelay:0.0} ticks";
	}

	private void Finish(bool pass, string detail)
	{
		_done = true;
		GD.Print($"AUTOTEST {Role} {(pass ? "PASS" : "FAIL")}: {detail}");
		if (_stay)
			return;
		// Linger so the other side can finish its own checks before we drop out.
		GetTree().CreateTimer(Role == "host" ? 2.0 : 0.5).Timeout += () => GetTree().Quit(pass ? 0 : 1);
	}
}
