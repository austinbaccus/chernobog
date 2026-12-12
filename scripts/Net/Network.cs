using System.Collections.Generic;
using System.Linq;
using Godot;

namespace Chernobog.Net;

/// <summary>
/// Autoload "Network". Hosting (listen server) and joining over ENet, the
/// lobby player list, the version check, and the router port while hosting.
/// The host is always peer 1 and owns the game state; clients ask it to do
/// things through RPCs.
/// </summary>
public partial class Network : Node
{
	public const int DefaultPort = 7777;
	public const int MaxPlayers = 8;
	public const string GameScene = "res://scenes/World.tscn";
	public const string MainMenuScene = "res://scenes/MainMenu.tscn";
	private const double JoinTimeoutSeconds = 10.0;

	public static Network Instance { get; private set; }

	[Signal] public delegate void PlayersChangedEventHandler();
	[Signal] public delegate void JoinedEventHandler();
	[Signal] public delegate void PortMapperChangedEventHandler();

	/// <summary>Peer id -> display name, the same on every machine.</summary>
	public Dictionary<long, string> Players { get; } = new();
	/// <summary>
	/// Each player's slot (0 = host), which picks their colour and spawn point.
	/// The host gives a newcomer the lowest free slot, so players who join a
	/// game in progress never take someone else's.
	/// </summary>
	public Dictionary<long, int> Slots { get; } = new();
	public int SlotOf(long id) => Slots.GetValueOrDefault(id, 0);
	public bool IsHosting { get; private set; }
	public bool IsOnline => Multiplayer.MultiplayerPeer is ENetMultiplayerPeer;
	public bool InGame { get; private set; }
	public PortMapper PortMapper { get; } = new();
	public int Port { get; private set; } = DefaultPort;
	/// <summary>Why the last session ended, shown on the main menu once.</summary>
	public string LastMessage { get; set; } = "";
	/// <summary>Why the last session ended; unlike LastMessage, never cleared.</summary>
	public string LastEndReason { get; private set; } = "";
	public string LocalName { get; set; } = "Player";

	/// <summary>Builds that don't match exactly can't play together.</summary>
	public string Version { get; set; }

	private SceneTreeTimer _joinTimer;

	public override void _EnterTree()
	{
		Instance = this;
		Version = ProjectSettings.GetSetting("application/config/version").AsString();
	}

	public override void _Ready()
	{
		Multiplayer.PeerConnected += OnPeerConnected;
		Multiplayer.PeerDisconnected += OnPeerDisconnected;
		Multiplayer.ConnectedToServer += OnConnectedToServer;
		Multiplayer.ConnectionFailed += OnConnectionFailed;
		Multiplayer.ServerDisconnected += OnServerDisconnected;
		PortMapper.Finished += () => EmitSignal(SignalName.PortMapperChanged);
		GetTree().AutoAcceptQuit = false;

		foreach (var arg in OS.GetCmdlineUserArgs())
		{
			if (arg.StartsWith("--autotest="))
				AddChild(new AutoTest { Role = arg.Split('=', 2)[1] });
			else if (arg.StartsWith("--name="))
				LocalName = arg.Split('=', 2)[1];
			else if (arg.StartsWith("--fake-version="))
				Version = arg.Split('=', 2)[1];
		}
	}

	public override void _Notification(int what)
	{
		if (what == NotificationWMCloseRequest)
		{
			Leave();
			GetTree().Quit();
		}
	}

	public override void _ExitTree()
	{
		PortMapper.Close();
	}

	// --- Hosting and joining --------------------------------------------------

	/// <summary>Starts a listen server on this machine. Returns "" or an error.</summary>
	public string Host(string name, int port = DefaultPort)
	{
		Leave();
		var peer = new ENetMultiplayerPeer();
		var err = peer.CreateServer(port, MaxPlayers);
		if (err != Error.Ok)
			return err == Error.AlreadyInUse || err == Error.CantCreate
				? $"Port {port} is busy. Is another copy of the game hosting?"
				: $"Couldn't start the server ({err}).";
		Multiplayer.MultiplayerPeer = peer;
		IsHosting = true;
		Port = port;
		LocalName = name;
		Players[1] = name;
		Slots[1] = 0;
		PortMapper.Open(port);
		EmitSignal(SignalName.PortMapperChanged);
		EmitSignal(SignalName.PlayersChanged);
		return "";
	}

	/// <summary>Connects to a host. address may be "ip" or "ip:port".</summary>
	public string Join(string address, string name)
	{
		Leave();
		address = address.Trim();
		int port = DefaultPort;
		int colon = address.LastIndexOf(':');
		if (colon > 0 && address.Count(c => c == ':') == 1)
		{
			if (!int.TryParse(address[(colon + 1)..], out port))
				return "That port isn't a number.";
			address = address[..colon];
		}
		if (address == "")
			return "Type the host's address first.";
		var peer = new ENetMultiplayerPeer();
		var err = peer.CreateClient(address, port);
		if (err != Error.Ok)
			return $"Couldn't connect to {address} ({err}).";
		Multiplayer.MultiplayerPeer = peer;
		LocalName = name;
		Port = port;
		_joinTimer = GetTree().CreateTimer(JoinTimeoutSeconds);
		_joinTimer.Timeout += () =>
		{
			if (IsOnline && !IsHosting && !Players.ContainsKey(Multiplayer.GetUniqueId()))
				EndSession($"No answer from {address}:{port}. Check the address, and that the host's port is open.");
		};
		return "";
	}

	/// <summary>Disconnects and closes the router port. Safe to call any time.</summary>
	public void Leave()
	{
		if (Multiplayer.MultiplayerPeer is ENetMultiplayerPeer enet)
		{
			enet.Close();
		}
		Multiplayer.MultiplayerPeer = new OfflineMultiplayerPeer();
		if (IsHosting)
			PortMapper.Close();
		IsHosting = false;
		InGame = false;
		Players.Clear();
		Slots.Clear();
		_joinTimer = null;
	}

	/// <summary>Leaves and goes back to the main menu, which shows message.</summary>
	public void EndSession(string message)
	{
		LastMessage = message;
		LastEndReason = message;
		Leave();
		GetTree().ChangeSceneToFile(MainMenuScene);
	}

	/// <summary>Host only: everyone in the lobby loads the game.</summary>
	public void StartGame()
	{
		if (!IsHosting)
			return;
		Rpc(MethodName.LoadGame);
	}

	// --- Engine callbacks -------------------------------------------------------

	private void OnPeerConnected(long id)
	{
		// Nothing until the peer says hello with its name and version.
	}

	private void OnPeerDisconnected(long id)
	{
		if (!IsHosting || !Players.Remove(id))
			return;
		BroadcastPlayers();
	}

	private void OnConnectedToServer()
	{
		RpcId(1, MethodName.Hello, LocalName, Version);
	}

	private void OnConnectionFailed()
	{
		EndSession("Couldn't connect to the host.");
	}

	private void OnServerDisconnected()
	{
		EndSession("The host left the game.");
	}

	// --- RPCs ---------------------------------------------------------------------

	[Rpc(MultiplayerApi.RpcMode.AnyPeer, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
	private void Hello(string name, string version)
	{
		if (!IsHosting)
			return;
		long id = Multiplayer.GetRemoteSenderId();
		string reason = "";
		if (version != Version)
			reason = $"Version mismatch: the host has {Version} and you have {version}. Update the game and try again.";
		if (reason != "")
		{
			RpcId(id, MethodName.Rejected, reason);
			// Give the message a moment to arrive before dropping the peer.
			GetTree().CreateTimer(0.5).Timeout += () =>
			{
				if (Multiplayer.MultiplayerPeer is ENetMultiplayerPeer enet && Multiplayer.GetPeers().Contains((int)id))
					enet.DisconnectPeer((int)id);
			};
			return;
		}
		name = name.StripEdges();
		if (name == "")
			name = "Player";
		if (name.Length > 24)
			name = name[..24];
		Players[id] = UniqueName(name);
		int slot = 0;
		while (Slots.ContainsValue(slot))
			slot++;
		Slots[id] = slot;
		// A game in progress: the newcomer goes straight into it. (Before the
		// player list, so its main menu knows not to open the lobby.)
		if (InGame)
			RpcId(id, MethodName.LoadGame);
		BroadcastPlayers();
	}

	[Rpc(MultiplayerApi.RpcMode.Authority, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
	private void Rejected(string reason)
	{
		EndSession(reason);
	}

	[Rpc(MultiplayerApi.RpcMode.Authority, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
	private void SyncPlayers(Godot.Collections.Dictionary players, Godot.Collections.Dictionary slots)
	{
		bool firstTime = !Players.ContainsKey(Multiplayer.GetUniqueId());
		Players.Clear();
		foreach (var (k, v) in players)
			Players[k.AsInt64()] = v.AsString();
		Slots.Clear();
		foreach (var (k, v) in slots)
			Slots[k.AsInt64()] = v.AsInt32();
		if (firstTime && Players.ContainsKey(Multiplayer.GetUniqueId()))
			EmitSignal(SignalName.Joined);
		EmitSignal(SignalName.PlayersChanged);
	}

	[Rpc(MultiplayerApi.RpcMode.Authority, CallLocal = true, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
	private void LoadGame()
	{
		InGame = true;
		GetTree().ChangeSceneToFile(GameScene);
	}

	private void BroadcastPlayers()
	{
		var dict = new Godot.Collections.Dictionary();
		foreach (var (k, v) in Players)
			dict[k] = v;
		foreach (var gone in Slots.Keys.Where(id => !Players.ContainsKey(id)).ToList())
			Slots.Remove(gone);
		var slots = new Godot.Collections.Dictionary();
		foreach (var (k, v) in Slots)
			slots[k] = v;
		Rpc(MethodName.SyncPlayers, dict, slots);
		EmitSignal(SignalName.PlayersChanged);
	}

	private string UniqueName(string name)
	{
		string candidate = name;
		for (int i = 2; Players.Values.Contains(candidate); i++)
			candidate = $"{name} {i}";
		return candidate;
	}

	// --- Addresses to share -------------------------------------------------------

	/// <summary>Addresses friends can use to reach this machine, with a label each.</summary>
	public List<(string Label, string Address)> ShareableAddresses()
	{
		var list = new List<(string, string)>();
		if (PortMapper.Status == PortMapper.State.Open && PortMapper.PublicAddress != "")
			list.Add(("Internet", PortMapper.PublicAddress));
		foreach (var ip in IP.GetLocalAddresses())
		{
			if (ip.Contains(':') || ip.StartsWith("127.") || ip.StartsWith("169.254."))
				continue;
			var parts = ip.Split('.');
			bool tailscale = parts.Length == 4 && parts[0] == "100"
				&& int.TryParse(parts[1], out int b) && b >= 64 && b <= 127;
			list.Add((tailscale ? "Tailscale" : "Same network", ip));
		}
		return list;
	}
}
