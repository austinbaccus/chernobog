using System.Collections.Generic;
using System.Linq;
using Chernobog.Net;
using Godot;

namespace Chernobog.Sandbox;

/// <summary>
/// Multiplayer test map: every player gets a cube and right-clicks to move
/// it. The host owns all cubes and moves them; clients only send move
/// requests. This proves hosting, joining and syncing work before the real
/// game is built on top.
/// </summary>
public partial class Sandbox : Node3D
{
	private const float GroundSize = 40f;
	private static readonly float[] Shades = { 0.95f, 0.1f, 0.5f, 0.75f, 0.3f, 0.85f, 0.2f, 0.62f };

	private Node3D _players;
	private Camera3D _camera;
	private Label _hud;
	private readonly HashSet<long> _readyPeers = new();
	private bool _spawned;

	public override void _Ready()
	{
		_players = GetNode<Node3D>("Players");
		BuildWorld();
		Multiplayer.PeerDisconnected += OnPeerDisconnected;

		if (Multiplayer.IsServer())
		{
			_readyPeers.Add(1);
			// Don't wait forever for a client whose load stalls.
			GetTree().CreateTimer(10.0).Timeout += SpawnAll;
			TrySpawnAll();
		}
		else
		{
			RpcId(1, MethodName.ClientReady);
		}
	}

	public override void _ExitTree()
	{
		Multiplayer.PeerDisconnected -= OnPeerDisconnected;
	}

	private void BuildWorld()
	{
		var env = new WorldEnvironment
		{
			Environment = new Godot.Environment
			{
				BackgroundMode = Godot.Environment.BGMode.Color,
				BackgroundColor = new Color(0.85f, 0.85f, 0.85f),
				AmbientLightSource = Godot.Environment.AmbientSource.Color,
				AmbientLightColor = Colors.White,
				AmbientLightEnergy = 0.4f,
			},
		};
		AddChild(env);
		AddChild(new DirectionalLight3D { RotationDegrees = new Vector3(-55, -30, 0), ShadowEnabled = true });
		AddChild(new MeshInstance3D
		{
			Mesh = new PlaneMesh { Size = new Vector2(GroundSize, GroundSize) },
			MaterialOverride = new StandardMaterial3D { AlbedoColor = new Color(0.7f, 0.7f, 0.7f) },
		});
		_camera = new Camera3D { Position = new Vector3(0, 16, 13) };
		AddChild(_camera);
		_camera.LookAt(Vector3.Zero);

		var layer = new CanvasLayer();
		AddChild(layer);
		_hud = new Label { Position = new Vector2(12, 10), Modulate = new Color(0.1f, 0.1f, 0.1f) };
		layer.AddChild(_hud);
	}

	public override void _Process(double delta)
	{
		var net = Network.Instance;
		string ping = "";
		if (!Multiplayer.IsServer() && Multiplayer.MultiplayerPeer is ENetMultiplayerPeer enet)
		{
			var host = enet.GetPeer(1);
			if (host != null)
				ping = $"   ·   Ping {host.GetStatistic(ENetPacketPeer.PeerStatistic.RoundTripTime):0} ms";
		}
		_hud.Text = $"Multiplayer test   ·   {net.Players.Count} player(s){ping}\n"
			+ "Right-click to move your cube   ·   Esc to leave";
	}

	public override void _UnhandledInput(InputEvent e)
	{
		if (e is InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Right } mb)
		{
			var from = _camera.ProjectRayOrigin(mb.Position);
			var dir = _camera.ProjectRayNormal(mb.Position);
			var hit = new Plane(Vector3.Up, 0).IntersectsRay(from, dir);
			if (hit is Vector3 p)
				MoveMyCube(p);
		}
		else if (e is InputEventKey { Pressed: true, Keycode: Key.Escape })
		{
			Network.Instance.EndSession(Multiplayer.IsServer() ? "You stopped hosting." : "");
		}
	}

	/// <summary>Asks the host to move this player's cube.</summary>
	public void MoveMyCube(Vector3 target)
	{
		RpcId(1, MethodName.RequestMove, target);
	}

	public PlayerCube CubeOf(long peerId) => _players.GetNodeOrNull<PlayerCube>(peerId.ToString());

	public int CubeCount => _players.GetChildCount();

	// --- Host side ----------------------------------------------------------------

	[Rpc(MultiplayerApi.RpcMode.AnyPeer, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
	private void ClientReady()
	{
		if (!Multiplayer.IsServer())
			return;
		_readyPeers.Add(Multiplayer.GetRemoteSenderId());
		TrySpawnAll();
	}

	[Rpc(MultiplayerApi.RpcMode.AnyPeer, CallLocal = true, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
	private void RequestMove(Vector3 target)
	{
		if (!Multiplayer.IsServer())
			return;
		long sender = Multiplayer.GetRemoteSenderId();
		if (sender == 0)
			sender = 1; // Called locally by the host.
		var cube = CubeOf(sender);
		if (cube == null)
			return;
		float half = GroundSize / 2 - 1;
		cube.Target = new Vector3(Mathf.Clamp(target.X, -half, half), 0, Mathf.Clamp(target.Z, -half, half));
	}

	private void TrySpawnAll()
	{
		if (Network.Instance.Players.Keys.All(_readyPeers.Contains))
			SpawnAll();
	}

	/// <summary>
	/// Spawns every cube once all clients have loaded this scene, so the spawn
	/// messages find the scene on their side.
	/// </summary>
	private void SpawnAll()
	{
		if (_spawned || !IsInsideTree() || !Multiplayer.IsServer())
			return;
		_spawned = true;
		var scene = GD.Load<PackedScene>("res://scenes/PlayerCube.tscn");
		int i = 0;
		foreach (var (id, name) in Network.Instance.Players.OrderBy(p => p.Key))
		{
			var cube = scene.Instantiate<PlayerCube>();
			cube.Name = id.ToString();
			cube.PeerId = id;
			cube.PlayerName = name;
			cube.Shade = Shades[i % Shades.Length];
			cube.Position = new Vector3((i - (Network.Instance.Players.Count - 1) / 2f) * 3f, 0, 0);
			_players.AddChild(cube, true);
			i++;
		}
	}

	private void OnPeerDisconnected(long id)
	{
		if (Multiplayer.IsServer())
			CubeOf(id)?.QueueFree();
	}
}
