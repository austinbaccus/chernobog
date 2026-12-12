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

	private const double TimeoutSeconds = 40.0;

	private int _expect = 2;
	private string _address = "127.0.0.1";
	private double _elapsed;
	private bool _started;
	private bool _moveSent;
	private bool _done;
	private string _shotPath = "";
	private double _shotAt = 3.0;
	private bool _stay;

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
			else if (arg.StartsWith("--screenshot="))
				_shotPath = arg.Split('=', 2)[1];
			else if (arg.StartsWith("--shot-at="))
				_shotAt = double.Parse(arg.Split('=', 2)[1], System.Globalization.CultureInfo.InvariantCulture);
		}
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
				if (scene is World hostWorld && hostWorld.Field.Built)
				{
					var mine = hostWorld.CharacterOf(1);
					if (mine == null || hostWorld.PilotId == 0 || hostWorld.PilotId == 1)
						break;
					if (hostWorld.Ship.Position.Length() < 15f)
						break;
					// The ship flew off with us aboard: we should still be standing on the deck.
					var p = mine.Position;
					bool onDeck = Mathf.Abs(p.Y - Ship.DeckTop) < 0.3f && Mathf.Abs(p.X) < 4f && Mathf.Abs(p.Z) < 8f;
					if (!onDeck)
						Finish(false, $"host fell off the moving deck (at {p})");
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
					world.BotControl = true;
					if (world.PilotId != 0 && world.PilotId != me.PeerId)
					{
						// Someone else got to the helm first: ride along and stay on the deck.
						world.BotMove = Vector2.Zero;
						var p = me.Position;
						if (world.Ship.Position.Length() > 15f && Mathf.Abs(p.Y - Ship.DeckTop) < 0.3f)
							Finish(true, $"rode the ship {world.Ship.Position.Length():0} m on the deck; field={world.Field.Checksum:F3}");
						break;
					}
					if (world.PilotId != me.PeerId)
					{
						// Walk forward to the helm, then ask for it.
						var d = me.Position - Ship.HelmSeat;
						bool near = new Vector2(d.X, d.Z).Length() < 1.2f;
						world.BotMove = near ? Vector2.Zero : new Vector2(0, -1);
						if (near && !_moveSent)
						{
							_moveSent = true;
							world.RequestHelmToggle();
						}
						break;
					}
					world.BotThrust = new Vector3(0, 0, -1);
					if (world.Ship.Position.Length() > 15f)
						Finish(true, $"walked to the helm and flew the ship {world.Ship.Position.Length():0} m; field={world.Field.Checksum:F3}");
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
