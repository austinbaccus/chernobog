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
	// ENet drops a peer when its reliable packets go unacknowledged. Its default
	// gives up after about 5 s, which a Wi-Fi hiccup or a long frame on either end
	// can reach over the internet. Ride out up to 15 s (30 s at most) instead.
	private const int TimeoutLimit = 32;
	private const int TimeoutMinMs = 15000;
	private const int TimeoutMaxMs = 30000;
	/// <summary>Seconds without a packet before a peer counts as gone quiet.</summary>
	public const double QuietSeconds = 1.0;
	private const double StatsLogSeconds = 15.0;
	private const double HitchSeconds = 0.25;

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

	/// <summary>What we last knew about each connected peer, for the log and for disconnect messages.</summary>
	private class PeerInfo
	{
		public double LastHeard;     // seconds (Now), last packet from them
		public double Rtt, RttVar;   // ms
		public double Loss;          // 0..1
		public double WorstLoss;     // 0..1, since the last stats line
		public double LongestQuiet;  // s, since the last stats line
		public bool Quiet;
		public string Reason = "";   // set when they told us why they're going
	}
	private readonly Dictionary<long, PeerInfo> _peers = new();
	private double _nextStatsLog;
	private double _nextSample;
	/// <summary>Why the host said it's ending the session, if it did.</summary>
	private string _hostReason = "";

	private static double Now => Time.GetTicksMsec() / 1000.0;

	/// <summary>Writes a timestamped line to the console and godot.log.</summary>
	public static void Log(string text)
	{
		GD.Print($"[{Time.GetDatetimeStringFromSystem(false, true)}] NET {text}");
	}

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

	public override void _Process(double delta)
	{
		if (delta > HitchSeconds && IsOnline)
			Log($"slow frame: {delta:0.00} s (no packets are handled during a frame)");
		if (!IsOnline || Multiplayer.MultiplayerPeer is not ENetMultiplayerPeer enet)
			return;
		double now = Now;
		if (now >= _nextSample)
		{
			_nextSample = now + 0.25;
			SampleStats(enet, now);
		}
		if (InGame && now >= _nextStatsLog)
		{
			_nextStatsLog = now + StatsLogSeconds;
			foreach (var (id, p) in _peers)
			{
				double gap = System.Math.Max(p.LongestQuiet, now - p.LastHeard);
				Log($"{Who(id)}: ping {p.Rtt:0} ms (±{p.RttVar:0}), loss {p.Loss * 100:0.0}% (worst {p.WorstLoss * 100:0.0}%), "
					+ $"longest gap {gap:0.00} s");
				p.WorstLoss = p.Loss;
				p.LongestQuiet = 0;
			}
		}
	}

	/// <summary>Call whenever a game packet arrives from a peer (the host is peer 1).</summary>
	public void Heard(long id)
	{
		if (!_peers.TryGetValue(id, out var p))
			return;
		double now = Now;
		double gap = now - p.LastHeard;
		if (p.Quiet)
		{
			p.Quiet = false;
			Log($"{Who(id)} is back after {gap:0.0} s of silence");
		}
		p.LongestQuiet = System.Math.Max(p.LongestQuiet, gap);
		p.LastHeard = now;
	}

	/// <summary>Seconds since the last packet from a peer (the host is peer 1); 0 if unknown.</summary>
	public double SilenceFrom(long id) => _peers.TryGetValue(id, out var p) ? Now - p.LastHeard : 0;

	private void SampleStats(ENetMultiplayerPeer enet, double now)
	{
		foreach (var (id, p) in _peers)
		{
			var packetPeer = enet.GetPeer((int)id);
			if (packetPeer == null || !packetPeer.IsActive())
				continue;
			p.Rtt = packetPeer.GetStatistic(ENetPacketPeer.PeerStatistic.RoundTripTime);
			p.RttVar = packetPeer.GetStatistic(ENetPacketPeer.PeerStatistic.RoundTripTimeVariance);
			// ENet keeps packet loss as a fraction of 65536.
			p.Loss = packetPeer.GetStatistic(ENetPacketPeer.PeerStatistic.PacketLoss) / 65536.0;
			p.WorstLoss = System.Math.Max(p.WorstLoss, p.Loss);
			double silent = now - p.LastHeard;
			if (InGame && !p.Quiet && silent >= QuietSeconds)
			{
				p.Quiet = true;
				Log($"nothing from {Who(id)} for {silent:0.0} s (ping was {p.Rtt:0} ms, loss {p.Loss * 100:0.0}%)");
			}
		}
	}

	private void TrackPeer(long id)
	{
		_peers[id] = new PeerInfo { LastHeard = Now };
		if (Multiplayer.MultiplayerPeer is ENetMultiplayerPeer enet)
			enet.GetPeer((int)id)?.SetTimeout(TimeoutLimit, TimeoutMinMs, TimeoutMaxMs);
	}

	private string Who(long id)
	{
		string name = Players.GetValueOrDefault(id, "");
		return id == 1 ? "the host" + (name != "" ? $" ({name})" : "") : $"peer {id}" + (name != "" ? $" ({name})" : "");
	}

	/// <summary>Why a peer's connection ended, as well as we can tell, with its last ping and loss.</summary>
	private string DescribeLoss(long id, out bool timedOut)
	{
		timedOut = false;
		if (!_peers.TryGetValue(id, out var p))
			return "disconnected";
		if (p.Reason != "")
			return p.Reason;
		double silent = Now - p.LastHeard;
		string stats = $"ping {p.Rtt:0} ms, packet loss {p.Loss * 100:0.0}%";
		if (!InGame)
		{
			// The lobby sends nothing regularly, so silence says nothing there.
			timedOut = true;
			return $"connection lost ({stats})";
		}
		// A clean disconnect arrives right away; a timeout follows seconds of silence.
		if (silent >= 3.0)
		{
			timedOut = true;
			return $"connection timed out after {silent:0} s with no packets ({stats} before it went quiet)";
		}
		return $"connection closed without a goodbye ({stats})";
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
		Log($"hosting on UDP {port}, version {Version}");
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
		Log($"joining {address}:{port}, version {Version}");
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
			// Say why before hanging up, so the other end can tell a quit from a lost connection.
			if (enet.GetConnectionStatus() == MultiplayerPeer.ConnectionStatus.Connected)
			{
				if (IsHosting && Multiplayer.GetPeers().Length > 0)
					Rpc(MethodName.Goodbye, "The host closed the game.");
				else if (!IsHosting)
					RpcId(1, MethodName.Goodbye, "left the game");
				enet.Host?.Flush();
				// Closing sends the disconnect at once, and an ENet client throws away whatever
				// arrived alongside it, goodbye included. Let the goodbye land first.
				OS.DelayMsec(150);
			}
			enet.Close();
			Log(IsHosting ? "stopped hosting" : "disconnected from the host");
		}
		Multiplayer.MultiplayerPeer = new OfflineMultiplayerPeer();
		if (IsHosting)
			PortMapper.Close();
		IsHosting = false;
		InGame = false;
		Players.Clear();
		Slots.Clear();
		_peers.Clear();
		_hostReason = "";
		_joinTimer = null;
	}

	/// <summary>Leaves and goes back to the main menu, which shows message.</summary>
	public void EndSession(string message)
	{
		LastMessage = message;
		LastEndReason = message;
		if (message != "")
			Log($"session ended: {message}");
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
		// Clients also hear about each other, but only the host has a connection to them.
		if (!IsHosting)
			return;
		TrackPeer(id);
		Log($"peer {id} connected");
	}

	private void OnPeerDisconnected(long id)
	{
		if (!IsHosting)
			return;
		string why = DescribeLoss(id, out _);
		Log($"{Who(id)} disconnected: {why}");
		_peers.Remove(id);
		if (!Players.Remove(id))
			return;
		BroadcastPlayers();
	}

	private void OnConnectedToServer()
	{
		TrackPeer(1);
		Log($"connected to the host as peer {Multiplayer.GetUniqueId()}");
		RpcId(1, MethodName.Hello, LocalName, Version);
	}

	private void OnConnectionFailed()
	{
		EndSession("Couldn't connect to the host.");
	}

	private void OnServerDisconnected()
	{
		if (_hostReason != "")
		{
			EndSession(_hostReason);
			return;
		}
		string why = DescribeLoss(1, out bool timedOut);
		EndSession(timedOut
			? $"Lost the connection to the host: {why}. The host may still be running; try joining again."
			: $"The host dropped the connection: {why}.");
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
			Log($"turning away peer {id} ('{name}', version {version}): {reason}");
			if (_peers.TryGetValue(id, out var p))
				p.Reason = $"turned away: {reason}";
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
		Log($"{Who(id)} joined the {(InGame ? "game in progress" : "lobby")} (slot {slot})");
		// A game in progress: the newcomer goes straight into it. (Before the
		// player list, so its main menu knows not to open the lobby.)
		if (InGame)
			RpcId(id, MethodName.LoadGame);
		BroadcastPlayers();
	}

	/// <summary>Sent just before hanging up: by the host to everyone, or by a client to the host.</summary>
	[Rpc(MultiplayerApi.RpcMode.AnyPeer, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
	private void Goodbye(string reason)
	{
		long id = Multiplayer.GetRemoteSenderId();
		if (id == 1 && _hostReason == "")
			_hostReason = reason;
		else if (IsHosting && _peers.TryGetValue(id, out var p) && p.Reason == "")
			p.Reason = reason;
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
		_nextStatsLog = Now + StatsLogSeconds;
		foreach (var p in _peers.Values)
			p.LastHeard = Now;
		Log($"game started with {Players.Count} player(s): {string.Join(", ", Players.Select(kv => $"{kv.Key}={kv.Value}"))}");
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
