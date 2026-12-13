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
/// host checks its own body stayed on the moving ship's bridge. With more joiners,
/// the ones who don't get the helm check they rode along.
/// With --ladder on both, the joining player instead climbs down the corridor
/// ladder and walks along the crawl deck, and the host checks it saw that.
/// With --torpedo on both, the joining player instead mans the weapons
/// station and launches a torpedo, and both check they saw it explode.
/// With --enemy as well as --torpedo, the host first parks an enemy ship
/// dead ahead, and both check the torpedo destroyed it.
/// With --engineer on both, the joining player instead walks to the reactor
/// station and turns the reactor up, and both check output, thrust and heat rose.
/// With --captain on both, the joining player instead sits in the captain's
/// chair and switches the emergency lighting on.
/// With --mix on both, it instead walks to the front port thruster's screen
/// and changes that thruster's fuel mix (--mix-rear: the rear port one, in the engine room).
/// With --hunted on both, the host parks an enemy ship ahead with its nose
/// at us; both check it turns red and its torpedo goes off against the hull.
/// With --drone on both, the joining player instead walks to the drone
/// station, launches the drone, flies it away from the ship and hands
/// control back, and the host checks it saw the drone fly.
/// With --radar on both, the joining player instead walks to the radar
/// station and mans it, and checks the radar picture came up with rocks on it.
/// With --reactor on both, the joining player instead walks aft into the
/// engine room, up against the reactor, and checks it stops them and pulses.
/// Add --outside to look at the ship from a camera off its port quarter
/// instead of through this player's eyes (for screenshots of the hull).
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
	private bool _ladder;
	private bool _tune, _tuneSent;
	private bool _late;
	private bool _torpedo, _drone, _radar, _reactor;
	private bool _outside;
	private bool _enemy, _engineer, _captain, _enemyPlaced, _lightsSent;
	private bool _mix, _hunted, _alertSeen;
	private int _mixAt; // which thruster's screen --mix goes to
	private int _enemiesSeen;
	private float _heatAtStart = -1f;
	private Camera3D _outsideCamera;
	private double _seenAt = -1, _arrivedAt = -1;
	private float _closest = 99f, _levelMin = 1f, _levelMax;
	private bool _actSent, _leftDrone;
	private double _actAt;
	private int _torpedoesSeen, _leg;
	private float _gimbalSeen;
	private float _topSpeedSeen, _engineSeen;
	private float _minY = 99, _maxY = -99;
	private double _flightStart = -1;
	private double ManeuverSeconds = 12;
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
			else if (arg.StartsWith("--maneuver="))
			{
				_maneuver = true;
				ManeuverSeconds = double.Parse(arg.Split('=', 2)[1], System.Globalization.CultureInfo.InvariantCulture);
			}
			else if (arg == "--ladder")
				_ladder = true;
			else if (arg == "--tune")
				_tune = true;
			else if (arg == "--late")
				_late = true;
			else if (arg == "--torpedo")
				_torpedo = true;
			else if (arg == "--drone")
				_drone = true;
			else if (arg == "--radar")
				_radar = true;
			else if (arg == "--outside")
				_outside = true;
			else if (arg == "--enemy")
				_enemy = true;
			else if (arg == "--engineer")
				_engineer = true;
			else if (arg == "--captain")
				_captain = true;
			else if (arg == "--mix" || arg == "--mix-rear")
			{
				_mix = true;
				_mixAt = arg == "--mix" ? 0 : 2;
			}
			else if (arg == "--hunted")
				_hunted = true;
			else if (arg == "--reactor")
				_reactor = true;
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
		if (_outside && scene is World outsideWorld && !IsInstanceValid(_outsideCamera))
		{
			_outsideCamera = new Camera3D { Position = new Vector3(-42f, 16f, 46f), Far = 4000f, Fov = 60f };
			outsideWorld.Ship.AddChild(_outsideCamera);
			_outsideCamera.LookAt(outsideWorld.Ship.ToGlobal(new Vector3(0f, 0f, 2f)), outsideWorld.Ship.Basis.Y);
		}
		if (IsInstanceValid(_outsideCamera))
			_outsideCamera.Current = true;
		if (Role != "reject" && net.LastEndReason != "")
		{
			Finish(false, $"the session ended: {net.LastEndReason}");
			return;
		}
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
					if (_ladder)
					{
						var climber = net.Players.Keys.Where(id => id != 1).Select(hostWorld.CharacterOf).FirstOrDefault(c => c != null);
						if (climber != null && OutOnDeck1(climber.Position))
							Finish(OnDeck(mine), $"saw the client climb down to the crawl deck (at {climber.Position}); host at {mine.Position}");
						break;
					}
					if (_hunted)
					{
						if (!_enemyPlaced)
						{
							_enemyPlaced = true;
							hostWorld.PlaceEnemy(hostWorld.Ship.GlobalTransform * new Vector3(0, 0, -85f), facingUs: true);
						}
						_alertSeen |= hostWorld.AnyAlert;
						if (hostWorld.ShipHits > 0)
							Finish(_alertSeen, $"an enemy ship saw us (turned red={_alertSeen}) and its torpedo went off against the hull; hits {hostWorld.ShipHits}");
						break;
					}
					if (_enemy && !_enemyPlaced)
					{
						// Dead ahead of the torpedo tube, inside the ring the field keeps clear of rocks.
						_enemyPlaced = true;
						hostWorld.PlaceEnemy(hostWorld.Ship.GlobalTransform * (Torpedo.LaunchPoint + new Vector3(0, 0, -75f)));
					}
					if (_torpedo)
					{
						if (hostWorld.Explosions > 0)
						{
							bool ok = OnDeck(mine) && hostWorld.TorpedoesLaunched > 0 && hostWorld.TorpedoesLeft == World.TorpedoStock - hostWorld.TorpedoesLaunched
								&& (!_enemy || hostWorld.EnemyCount == World.EnemyStart - 1);
							Finish(ok, $"saw the client's torpedo explode (launched {hostWorld.TorpedoesLaunched}, {hostWorld.TorpedoesLeft} left); enemy ships left {hostWorld.EnemyCount} of {World.EnemyStart}");
						}
						break;
					}
					if (_engineer)
					{
						if (hostWorld.ReactorOutput >= World.NormalOutput + 4 * World.OutputStep && _seenAt < 0)
						{
							_seenAt = _elapsed;
							_heatAtStart = hostWorld.Heat;
						}
						if (_seenAt >= 0 && _elapsed - _seenAt > 4)
							Finish(hostWorld.Heat > _heatAtStart + 2f && hostWorld.Ship.Power > 1.35f,
								$"saw the client turn the reactor up to {hostWorld.ReactorOutput:0} MJ; thrust at {hostWorld.Ship.Power * 100:0} %; heat rose {_heatAtStart:0.0} to {hostWorld.Heat:0.0} %");
						break;
					}
					if (_drone)
					{
						float away = hostWorld.Drone == null ? 0f : hostWorld.Drone.SimPosition.DistanceTo(hostWorld.Ship.GlobalTransform * Drone.LaunchPoint);
						if (away > DroneDistance)
							Finish(hostWorld.StationUser(Ship.DroneStation) > 1, $"saw the client's drone fly {away:0} m from the ship");
						break;
					}
					if (_radar || _reactor || _captain || _mix)
					{
						// Give the client time to look: pass a few seconds after it gets there.
						var other = net.Players.Keys.Where(id => id != 1).Select(hostWorld.CharacterOf).FirstOrDefault(c => c != null);
						bool there = _radar ? hostWorld.StationUser(Ship.Radar) > 1
							: _captain ? hostWorld.StationUser(Ship.Captain) > 1 && hostWorld.Ship.Emergency
							: _mix ?hostWorld.StationUser(Ship.MixFrontPort + _mixAt) > 1 && hostWorld.Mix(_mixAt) == 60f
							: other != null && other.Position.DistanceTo(hostWorld.Ship.ReactorAt with { Y = 0 }) < 2.5f;
						if (there && _seenAt < 0)
							_seenAt = _elapsed;
						if (_seenAt >= 0 && _elapsed - _seenAt > 5)
							Finish(true, _radar ? "saw the client man the radar station" :_captain ? "saw the client sit in the captain's chair and the emergency lighting come on" : _mix ?$"saw the client set the {Ship.ThrusterNames[_mixAt]} thruster to {hostWorld.Mix(_mixAt):0} % antimatter" : $"saw the client standing at the reactor (at {other?.Position})");
						break;
					}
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
					if (_ladder)
					{
						// Walk aft out of the bridge to the top of the corridor ladder, use it, then walk forward along the crawl deck.
						world.BotControl = true;
						var top = Ship.Ladders[0][^1];
						var here = new Vector2(me.Position.X, me.Position.Z);
						bool below = me.Position.Y < top.Y - 1f;
						var goal = below ? new Vector2(0f, -10f) : new Vector2(top.X, top.Z);
						world.BotMove = (goal - here).LimitLength(1f);
						if (!below && here.DistanceTo(goal) < 0.4f && !_moveSent)
						{
							_moveSent = true;
							world.RequestUse();
						}
						if (OutOnDeck1(me.Position))
							Finish(true, $"climbed down the corridor ladder and walked along the crawl deck (at {me.Position}); own corrections={me.Corrections}");
						break;
					}
					if (_hunted)
					{
						_alertSeen |= world.AnyAlert;
						if (world.Explosions > 0)
							Finish(_alertSeen, $"saw an enemy ship turn red={_alertSeen} and its torpedo explode");
						break;
					}
					if (_torpedo || _drone || _radar || _engineer || _captain || _mix)
					{
						Stations(world, me);
						break;
					}
					if (_reactor)
					{
						Reactor(world, me);
						break;
					}
					Measure(world, me, delta);
					if (_hostFlies || (world.PilotId != 0 && world.PilotId != me.PeerId))
					{
						// Someone else flies: ride along, walking about the deck, and stay on it.
						world.BotControl = true;
						float t = (float)_elapsed * 0.8f;
						var goal = new Vector2(0.9f * Mathf.Cos(t), -16.8f + 0.4f * Mathf.Sin(t)); // a loop in the open middle of the bridge
						world.BotMove = (goal - new Vector2(me.Position.X, me.Position.Z)).LimitLength(1f);
						if (_flightStart < 0)
							_flightStart = _elapsed;
						if (_late)
						{
							// Joined a game in progress: ride along for a while, in a slot of our own, and stay on the deck.
							if (_elapsed - _flightStart < 8)
								break;
							var slots = net.Players.Keys.Select(net.SlotOf).ToList();
							if (slots.Distinct().Count() != slots.Count)
								Finish(false, $"two players share a slot: {string.Join(", ", slots)}");
							else if (!OnDeck(me))
								Finish(false, $"joined late but fell off the deck (at {me.Position})");
							else
								Finish(true, $"joined a game in progress (slot {net.SlotOf(me.PeerId)} of {net.Players.Count}) and rode 8 s on the deck while the ship flew {world.Ship.Position.Length():0} m; {Smoothness(world, me)}; field={world.Field.Checksum:F3}");
							break;
						}
						if (_maneuver ? _elapsed - _flightStart > ManeuverSeconds + 3 : world.Ship.Position.Length() > FlightDistance)
						{
							if (OnDeck(me))
								Finish(true, $"rode the ship {world.Ship.Position.Length():0} m on the deck; {Smoothness(world, me)}; field={world.Field.Checksum:F3}");
							else
								Finish(false, $"fell off the moving deck (at {me.Position})");
						}
						break;
					}
					if (_tune && !_tuneSent)
					{
						// As if from the F3 menu: a much faster ship, which the host must fly too.
						_tuneSent = true;
						world.SetTuning(150f, 2f, 3f);
					}
					_topSpeedSeen = Mathf.Max(_topSpeedSeen, world.Ship.Velocity.Length());
					_engineSeen = Mathf.Max(_engineSeen, world.Ship.GetNode<ThrusterAudio>("ThrusterAudio").Thrust);
					_gimbalSeen = Mathf.Max(_gimbalSeen, world.Ship.GimbalNow);
					if (world.PilotId == me.PeerId && !_lightsSent)
					{
						_lightsSent = true;
						world.RequestAct(World.ActLights);
					}
					if (Fly(world, me))
					{
						if (_tune && _topSpeedSeen < 40f)
							Finish(false, $"tuned top speed to 150 m/s but the ship only reached {_topSpeedSeen:0} m/s");
						else if (_gimbalSeen < 0.03f)
							Finish(false, $"the thruster pods never swivelled (most {_gimbalSeen:0.000} rad)");
						else if (!world.Ship.HasReactor)
							Finish(false, "the model has no reactor core");
						else if (!world.LightsOn || !world.Ship.LightsOn || world.Ship.HeadLightCount < 2)
							Finish(false, $"the headlights did not come on (asked={world.LightsOn}, lit={world.Ship.LightsOn}, lamps={world.Ship.HeadLightCount})");
						else
							Finish(true, $"walked to the helm and flew the ship {world.Ship.Position.Length():0} m; top speed seen {_topSpeedSeen:0} m/s (tuned to {world.Ship.TopSpeed:0}); thruster pods swivelled up to {Mathf.RadToDeg(_gimbalSeen):0} degrees; {world.Ship.HeadLightCount} headlights on; engine sound level max {_engineSeen:0.00}; {Smoothness(world, me)}; field={world.Field.Checksum:F3}");
					}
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
			// Forward across the bridge to the helm. We face forward, so a move is a direction in ship space.
			var here = new Vector2(me.Position.X, me.Position.Z);
			if (_helmLeg < HelmPath.Length - 1 && here.DistanceTo(HelmPath[_helmLeg]) < 0.3f)
				_helmLeg++;
			var flat = HelmPath[_helmLeg] - here;
			bool near = _helmLeg == HelmPath.Length - 1 && flat.Length() < 0.5f; // close, so the helm is the nearest station
			world.BotMove = near ? Vector2.Zero : flat.Normalized();
			if (near && !_moveSent)
			{
				_moveSent = true;
				world.RequestUse();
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

	private const float DroneDistance = 40f;
	private static readonly Vector2[] WeaponsPath =
	{
		new(Ship.StationSeats[Ship.Weapons].X, -20.5f), new(Ship.StationSeats[Ship.Weapons].X, Ship.StationSeats[Ship.Weapons].Z),
	};
	// Aft out of the bridge door, down the corridor, and through the forward port side room's door to its console.
	private static readonly Vector2[] DronePath =
	{
		new(0f, -15f), new(0f, -9.5f), new(-4.4f, -9.5f), new(Ship.StationSeats[Ship.DroneStation].X, Ship.StationSeats[Ship.DroneStation].Z),
	};

	/// <summary>Walks to the weapons or drone station, mans it and uses it.</summary>
	private void Stations(World world, PlayerCharacter me)
	{
		world.BotControl = true;
		int station = _torpedo ? Ship.Weapons : _drone ? Ship.DroneStation : _engineer ? Ship.Engineering : _captain ? Ship.Captain :_mix ? Ship.MixFrontPort + _mixAt : Ship.Radar;
		_enemiesSeen = Mathf.Max(_enemiesSeen, world.EnemyCount);
		if (world.StationOf(me.PeerId) != station)
		{
			if (_moveSent)
				return; // asked for the station; waiting for the host
			var path = _torpedo ? WeaponsPath : _drone ? DronePath : _engineer ? EngineerPath : _captain ? CaptainPath :_mix ? (_mixAt == 0 ? MixPath : MixRearPath) : RadarPath;
			var here = new Vector2(me.Position.X, me.Position.Z);
			if (_leg < path.Length - 1 && here.DistanceTo(path[_leg]) < 0.3f)
				_leg++;
			var flat = path[_leg] - here;
			bool near = _leg == path.Length - 1 && flat.Length() < 0.5f;
			world.BotMove = near ? Vector2.Zero : flat.Normalized();
			if (near)
			{
				_moveSent = true;
				world.RequestUse();
			}
			return;
		}
		world.BotMove = Vector2.Zero;
		if (!_actSent)
		{
			_actSent = true;
			_actAt = _elapsed;
			_heatAtStart = world.Heat;
			if (_engineer)
			{
				for (int i = 0; i < 4; i++)
					world.RequestAct(World.ActRaise);
			}
			else if (_captain)
			{
				world.RequestAct(World.ActEmergency);
			}
			else if (_mix)
			{
				world.RequestAct(World.ActMixAnti);
				world.RequestAct(World.ActMixAnti);
			}
			else
			{
				world.RequestAct(World.ActMain);
			}
		}
		if (_mix)
		{
			if (_elapsed - _actAt > 3)
				Finish(world.Mix(_mixAt) == 60f && world.Mix(1) == 50f, $"manned the {Ship.ThrusterNames[_mixAt]} thruster's screen (at {me.Position}) and set its mix to {100 - world.Mix(_mixAt):0} % matter, {world.Mix(_mixAt):0} % antimatter");
			return;
		}
		if (_captain)
		{
			if (_elapsed - _actAt > 3)
				Finish(me.Position.DistanceTo(Ship.StationSeats[Ship.Captain]) < 0.1f && world.Emergency && world.Ship.Emergency && world.Ship.CabinLightCount > 0, $"sat in the captain's chair (at {me.Position}); emergency lighting on={world.Ship.Emergency} over {world.Ship.CabinLightCount} lamps; status shows {world.Ship.Velocity.Length():0} m/s, heat {world.Heat:0} %, reactor {world.ReactorOutput:0} MJ");
			return;
		}
		if (_engineer)
		{
			if (_elapsed - _actAt < 4)
				return;
			float want = World.NormalOutput + 4 * World.OutputStep;
			Finish(Mathf.Abs(world.ReactorOutput - want) < 0.1f && world.Heat > _heatAtStart + 2f && world.Ship.Power > 1.35f,
				$"manned the reactor station and turned it up to {world.ReactorOutput:0} MJ; thrust at {world.Ship.Power * 100:0} %; heat rose {_heatAtStart:0.0} to {world.Heat:0.0} %");
			return;
		}
		if (_torpedo)
		{
			_torpedoesSeen = Mathf.Max(_torpedoesSeen, world.TorpedoCount);
			if (world.Explosions > 0)
				Finish(_torpedoesSeen > 0 && world.TorpedoesLeft == World.TorpedoStock - 1 && (!_enemy || world.EnemyCount == _enemiesSeen - 1),
					$"manned the weapons station, launched a torpedo and saw it explode {_elapsed - _actAt:0.0} s later; {world.TorpedoesLeft} torpedoes left; enemy ships {world.EnemyCount} of {_enemiesSeen}");
			return;
		}
		if (_radar)
		{
			if (_arrivedAt < 0)
				_arrivedAt = _elapsed;
			if (_elapsed - _arrivedAt < 3)
				return;
			var seen = new System.Collections.Generic.List<(Vector3 Local, float Size, Chernobog.UI.RadarScreen.Kind Kind)>();
			world.RadarContacts(seen);
			int inRange = seen.Count(c => new Vector2(c.Local.X, c.Local.Z).Length() < Chernobog.UI.RadarScreen.Range && Mathf.Abs(c.Local.Y) < Chernobog.UI.RadarScreen.Range);
			int ships = seen.Count(c => c.Kind == Chernobog.UI.RadarScreen.Kind.Ship);
			Finish(world.RadarHudVisible && inRange > 0 && ships == World.EnemyStart && world.Ship.DoorHisses > 0,
				$"manned the radar station; radar picture up={world.RadarHudVisible} with {inRange} contacts in range, {ships} enemy ships on the map; doors hissed {world.Ship.DoorHisses} times on the way");
			return;
		}
		if (world.Drone == null)
			return;
		float away = world.Drone.Position.DistanceTo(world.Ship.GlobalTransform * Drone.LaunchPoint);
		if (!_leftDrone)
		{
			world.BotThrust = new Vector3(0, 0, -1);
			if (away > DroneDistance + 5f && world.DroneView)
			{
				_leftDrone = true;
				world.BotThrust = Vector3.Zero;
				world.RequestUse();
			}
			return;
		}
		if (!world.DroneFlown && !world.DroneView && world.StationOf(me.PeerId) == Ship.DroneStation)
		{
			var contacts = new System.Collections.Generic.List<(Vector3 Local, float Size, Chernobog.UI.RadarScreen.Kind Kind)>();
			world.RadarContacts(contacts);
			int drones = contacts.Count(c => c.Kind == Chernobog.UI.RadarScreen.Kind.Drone);
			Finish(drones == 1, $"manned the drone station, launched the drone, flew it {away:0} m from the ship and handed control back; radar has {contacts.Count} contacts, {drones} of them the drone");
		}
	}

	// Down the corridor beside the ladder shaft, and through the middle port side room's door to its console.
	private static readonly Vector2[] RadarPath =
	{
		new(0f, -15f), new(-2.2f, -12.5f), new(-2.2f, -4.2f), new(-4.4f, -4.2f), new(Ship.StationSeats[Ship.Radar].X, Ship.StationSeats[Ship.Radar].Z),
	};
	// Down the corridor beside the ladder shaft, through the aft hall and the engine room door, straight at the reactor.
	private static readonly Vector2[] ReactorPath =
	{
		new(0f, -15f), new(-2.2f, -12.5f), new(-2.2f, 1f), new(0f, 9.5f), new(0f, 12f), new(2.8f, 13.2f), new(2.8f, 16.4f),
	};
	// Across the bridge to the port wall, where the front port thruster's mount shows.
	private static readonly Vector2[] MixPath =
	{
		new(0f, -17.5f), new(-6f, -17f), new(Ship.StationSeats[Ship.MixFrontPort].X, Ship.StationSeats[Ship.MixFrontPort].Z),
	};
	// Aft to the engine room, round the reactor, and out along the recess to the rear port thruster.
	private static readonly Vector2[] MixRearPath =
	{
		new(0f, -15f), new(-2.2f, -12.5f), new(-2.2f, 1f), new(0f, 9.5f), new(0f, 12.3f), new(-3.5f, 13.5f), new(-6f, 20.04f),
		new(Ship.StationSeats[Ship.MixRearPort].X, Ship.StationSeats[Ship.MixRearPort].Z),
	};
	// Up beside the chair (the chair itself is in the way of standing on its spot).
	private static readonly Vector2[] CaptainPath =
	{
		new(1f, -19f), new(0.95f, Ship.StationSeats[Ship.Captain].Z),
	};
	// The same way aft, stopping at the console in front of the reactor.
	private static readonly Vector2[] EngineerPath =
	{
		new(0f, -15f), new(-2.2f, -12.5f), new(-2.2f, 1f), new(0f, 9.5f), new(Ship.StationSeats[Ship.Engineering].X, Ship.StationSeats[Ship.Engineering].Z),
	};

	/// <summary>Walks aft into the engine room and up against the reactor, then turns to look at it.</summary>
	private void Reactor(World world, PlayerCharacter me)
	{
		world.BotControl = true;
		var reactor = world.Ship.ReactorAt;
		if (!world.Ship.HasReactor)
		{
			Finish(false, "the model has no reactor core");
			return;
		}
		var here = new Vector2(me.Position.X, me.Position.Z);
		if (_leg < ReactorPath.Length && here.DistanceTo(ReactorPath[_leg]) < 0.3f)
			_leg++;
		if (_leg < ReactorPath.Length)
		{
			world.BotMove = (ReactorPath[_leg] - here).Normalized();
			return;
		}
		// In the engine room, to starboard of the reactor: walk straight at it (it should stop us), then back off and face it.
		if (_arrivedAt < 0)
			_arrivedAt = _elapsed;
		float gap = here.DistanceTo(new Vector2(reactor.X, reactor.Z));
		_closest = Mathf.Min(_closest, gap);
		_levelMin = Mathf.Min(_levelMin, world.Ship.ReactorLevel);
		_levelMax = Mathf.Max(_levelMax, world.Ship.ReactorLevel);
		double t = _elapsed - _arrivedAt;
		if (t < 2.5)
		{
			world.BotMove = (new Vector2(reactor.X, reactor.Z) - here).Normalized();
			return;
		}
		world.BotLook(Mathf.Pi / 2, 0f); // face port, at the reactor; moves are now relative to that
		world.BotMove = t < 3.2 ? new Vector2(0, 1) : Vector2.Zero; // back away a couple of metres
		if (t < 6.5)
			return;
		if (_closest < 0.9f)
			Finish(false, $"walked into the reactor (got within {_closest:0.00} m of its middle)");
		else if (_closest > 2.2f)
			Finish(false, $"never reached the reactor (closest {_closest:0.00} m)");
		else if (_levelMax - _levelMin < 0.6f)
			Finish(false, $"the reactor's glow did not pulse (level {_levelMin:0.00} to {_levelMax:0.00})");
		else
			Finish(true, $"walked aft to the reactor, which stopped us {_closest:0.00} m from its middle; its glow pulsed {_levelMin:0.00} to {_levelMax:0.00}");
	}

	// Round the captain's chair and computer, which stand behind the helm.
	private static readonly Vector2[] HelmPath =
	{
		new(0.95f, -19f), new(0.95f, -22.6f), new(Ship.HelmSeat.X, Ship.HelmSeat.Z),
	};
	private int _helmLeg;

	/// <summary>On the crawl deck, forward of the ladder.</summary>
	private static bool OutOnDeck1(Vector3 p) => Mathf.Abs(p.Y - Ship.LowerFloor) < 0.2f && p.Z < -9.3f && p.Z > -10.7f && Mathf.Abs(p.X) < 1.5f;

	/// <summary>Still standing where everyone starts, on the bridge.</summary>
	private static bool OnDeck(PlayerCharacter c) => Ship.OnUpperBridge(c.Position);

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
		if (_shotPath != "")
			_shotAt = 0; // finished before the screenshot was due: take it now, on the next frame
		if (_stay)
			return;
		// Linger so the other side can finish its own checks before we drop out.
		GetTree().CreateTimer(Role == "host" ? 2.0 : 0.5).Timeout += () =>
		{
			Network.Instance.Leave(); // hang up the way the game does, saying goodbye
			GetTree().Quit(pass ? 0 : 1);
		};
	}
}
