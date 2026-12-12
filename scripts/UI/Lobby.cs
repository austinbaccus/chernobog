using System.Linq;
using Chernobog.Net;
using Godot;

namespace Chernobog.UI;

/// <summary>
/// Waiting room. Lists who's connected; the host also sees the addresses to
/// give friends and whether the router port opened, and starts the game.
/// </summary>
public partial class Lobby : Control
{
	private VBoxContainer _players;
	private VBoxContainer _share;
	private Label _router;
	private Button _start;

	public override void _Ready()
	{
		var net = Network.Instance;
		var box = Ui.CenteredPanel(this, 480);
		Ui.Label(box, net.IsHosting ? "Hosting" : "Lobby", 32, center: true);

		Ui.Label(box, "Players", 20);
		_players = new VBoxContainer();
		box.AddChild(_players);

		if (net.IsHosting)
		{
			box.AddChild(new HSeparator());
			Ui.Label(box, "Give friends one of these addresses", 20);
			_share = new VBoxContainer();
			box.AddChild(_share);
			_router = Ui.Label(box, "", alpha: 0.8f);
			Ui.Label(box, "Same network = friends on your Wi-Fi. Internet works once the router port is open. Tailscale works if you both run it.",
				alpha: 0.6f);
			box.AddChild(new HSeparator());
			_start = Ui.Button(box, "Start game", "Start");
			_start.Pressed += net.StartGame;
		}
		else
		{
			Ui.Label(box, "Waiting for the host to start…", alpha: 0.6f);
		}
		Ui.Button(box, "Leave", "Leave").Pressed += () => net.EndSession("");

		net.PlayersChanged += Refresh;
		net.PortMapperChanged += Refresh;
		Refresh();
	}

	public override void _ExitTree()
	{
		Network.Instance.PlayersChanged -= Refresh;
		Network.Instance.PortMapperChanged -= Refresh;
	}

	private void Refresh()
	{
		var net = Network.Instance;
		foreach (var c in _players.GetChildren())
			c.QueueFree();
		foreach (var (id, name) in net.Players.OrderBy(p => p.Key))
		{
			string tags = (id == 1 ? " (host)" : "") + (id == Multiplayer.GetUniqueId() ? " (you)" : "");
			Ui.Label(_players, name + tags);
		}
		if (!net.IsHosting)
			return;

		foreach (var c in _share.GetChildren())
			c.QueueFree();
		foreach (var (label, address) in net.ShareableAddresses())
		{
			var row = new HBoxContainer();
			_share.AddChild(row);
			var l = Ui.Label(row, $"{label}: {address}");
			l.SizeFlagsHorizontal = SizeFlags.ExpandFill;
			var copy = new Button { Text = "Copy" };
			copy.Pressed += () => DisplayServer.ClipboardSet(address);
			row.AddChild(copy);
		}
		_router.Text = net.PortMapper.Status switch
		{
			PortMapper.State.Working => "Router: opening the port…",
			_ => "Router: " + net.PortMapper.Message,
		};
	}
}
