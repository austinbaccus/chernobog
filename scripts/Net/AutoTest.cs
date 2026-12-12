using System.Linq;
using Godot;

namespace Chernobog.Net;

/// <summary>
/// Scripted end-to-end check of hosting, joining and syncing, run as
/// separate processes on one machine:
///   Godot --headless -- --autotest=host --expect=2
///   Godot --headless -- --autotest=join
///   Godot --headless -- --autotest=reject --fake-version=0.0.0
/// Add --screenshot=/abs/path.png [--shot-at=seconds] to save the window
/// (not with --headless); --autotest=menu only takes the screenshot, and
/// --stay keeps the process running after its check.
/// Each prints "AUTOTEST &lt;role&gt; PASS" or "... FAIL: reason" and exits 0 or 1.
/// </summary>
public partial class AutoTest : Node
{
	public string Role = "";

	private const double TimeoutSeconds = 40.0;
	private static readonly Vector3 ClientTarget = new(10, 0, 6);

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
				if (scene is Sandbox.Sandbox hostMap)
				{
					long client = net.Players.Keys.FirstOrDefault(id => id != 1);
					var cube = client == 0 ? null : hostMap.CubeOf(client);
					if (cube != null && cube.Position.DistanceTo(ClientTarget) < 0.1f)
						Finish(true, $"client cube reached target; players={net.Players.Count}");
				}
				break;

			case "join":
				if (scene is Sandbox.Sandbox map)
				{
					var mine = map.CubeOf(Multiplayer.GetUniqueId());
					if (mine == null || map.CubeCount < _expect)
						break;
					if (!_moveSent)
					{
						_moveSent = true;
						map.MoveMyCube(ClientTarget);
					}
					var host = map.CubeOf(1);
					if (host == null || host.PlayerName != "Host" || mine.PlayerName != "Client")
					{
						Finish(false, $"spawn data missing (host='{host?.PlayerName}', mine='{mine.PlayerName}')");
						break;
					}
					if (mine.Position.DistanceTo(ClientTarget) < 0.1f)
						Finish(true, "own cube moved by host and synced back");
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
