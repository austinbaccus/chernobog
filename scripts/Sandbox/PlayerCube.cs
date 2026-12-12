using Godot;

namespace Chernobog.Sandbox;

/// <summary>
/// One player's cube in the test map. The host moves it; its position is
/// sent to everyone by the Sync node.
/// </summary>
public partial class PlayerCube : Node3D
{
	public const float Speed = 8f;

	[Export] public long PeerId { get; set; }
	[Export] public string PlayerName { get; set; } = "";
	[Export] public float Shade { get; set; } = 0.5f;

	/// <summary>Host only: where the cube is heading.</summary>
	public Vector3 Target { get; set; }

	public override void _Ready()
	{
		var mesh = new MeshInstance3D
		{
			Mesh = new BoxMesh { Size = new Vector3(1.2f, 1.2f, 1.2f) },
			MaterialOverride = new StandardMaterial3D { AlbedoColor = new Color(Shade, Shade, Shade) },
			Position = new Vector3(0, 0.6f, 0),
		};
		AddChild(mesh);
		AddChild(new Label3D
		{
			Text = PlayerName,
			Position = new Vector3(0, 1.8f, 0),
			Billboard = BaseMaterial3D.BillboardModeEnum.Enabled,
			Modulate = Colors.Black,
			OutlineModulate = Colors.White,
			FontSize = 48,
			PixelSize = 0.01f,
		});
		Target = Position;
	}

	public override void _PhysicsProcess(double delta)
	{
		if (!Multiplayer.IsServer())
			return;
		Position = Position.MoveToward(Target, Speed * (float)delta);
	}
}
