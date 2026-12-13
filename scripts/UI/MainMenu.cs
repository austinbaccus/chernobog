using Chernobog.Net;
using Godot;

namespace Chernobog.UI;

/// <summary>Title screen: pick a name, host a game or join one by address.</summary>
public partial class MainMenu : Control
{
	private const string SettingsPath = "user://settings.cfg";

	private LineEdit _name;
	private LineEdit _address;
	private Label _status;
	private Button _host;
	private Button _join;

	public override void _Ready()
	{
		Options.ApplySaved();
		var cfg = new ConfigFile();
		cfg.Load(SettingsPath);
		var net = Network.Instance;

		var box = Ui.CenteredPanel(this, 420);
		Ui.Label(box, "CHERNOBOG", 44, center: true);
		Ui.Label(box, "v" + net.Version, center: true, alpha: 0.6f);
		_name = Ui.Field(box, "Name", cfg.GetValue("player", "name", System.Environment.UserName).AsString(), "Name");

		box.AddChild(new HSeparator());
		_host = Ui.Button(box, "Host game", "Host");
		_host.Pressed += OnHost;

		box.AddChild(new HSeparator());
		_address = Ui.Field(box, "Address", cfg.GetValue("player", "last_address", "").AsString(), "Address");
		_address.PlaceholderText = "Host's IP, e.g. 203.0.113.7";
		_address.TextSubmitted += _ => OnJoin();
		_join = Ui.Button(box, "Join game", "Join");
		_join.Pressed += OnJoin;

		_status = Ui.Label(box, net.LastMessage, alpha: 0.8f);
		net.LastMessage = "";

		box.AddChild(new HSeparator());
		VBoxContainer options = null;
		options = Options.BuildMenu(() =>
		{
			options.Visible = false;
			box.Visible = true;
		}, darkText: true);
		box.GetParent().AddChild(options);
		Ui.Button(box, "Options", "Options").Pressed += () =>
		{
			box.Visible = false;
			options.Visible = true;
		};
		Ui.Button(box, "Quit").Pressed += () => GetTree().Root.PropagateNotification((int)NotificationWMCloseRequest);

		net.Joined += OnJoined;
	}

	public override void _ExitTree()
	{
		Network.Instance.Joined -= OnJoined;
	}

	private void Save()
	{
		var cfg = new ConfigFile();
		cfg.Load(SettingsPath);
		cfg.SetValue("player", "name", _name.Text.StripEdges());
		cfg.SetValue("player", "last_address", _address.Text.StripEdges());
		cfg.Save(SettingsPath);
	}

	private void OnHost()
	{
		Save();
		string err = Network.Instance.Host(_name.Text.StripEdges());
		if (err != "")
		{
			_status.Text = err;
			return;
		}
		GetTree().ChangeSceneToFile("res://scenes/Lobby.tscn");
	}

	private void OnJoin()
	{
		Save();
		string err = Network.Instance.Join(_address.Text, _name.Text.StripEdges());
		if (err != "")
		{
			_status.Text = err;
			return;
		}
		_status.Text = "Connecting…";
		_host.Disabled = true;
		_join.Disabled = true;
	}

	private void OnJoined()
	{
		// Joining a game that's already running goes straight into it (Network.LoadGame).
		if (Network.Instance.InGame)
			return;
		GetTree().ChangeSceneToFile("res://scenes/Lobby.tscn");
	}
}
