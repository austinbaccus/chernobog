using System.Collections.Generic;
using Chernobog.Gameplay;
using Godot;

namespace Chernobog.UI;

/// <summary>
/// The radar picture: the ship in the middle seen from above, its nose
/// toward the top, and a dot for everything within range. Asteroids are
/// green (bigger rocks are bigger dots, rocks well above or below are
/// fainter), other ships amber, the drone blue and torpedoes red. Drawn
/// both on the radar console aboard and, larger, for whoever mans it.
/// </summary>
public partial class RadarScreen : Control
{
	public enum Kind { Asteroid, Ship, Drone, Torpedo }

	/// <summary>Metres from the ship to the edge of the picture.</summary>
	public const float Range = 600f;

	public World World { get; set; }

	private readonly List<(Vector3 Local, float Size, Kind Kind)> _contacts = new();
	private static readonly Color Green = new(0.35f, 1f, 0.5f);

	/// <summary>How many dots the last picture showed (for tests).</summary>
	public int Shown { get; private set; }

	public override void _Process(double delta) => QueueRedraw();

	public override void _Draw()
	{
		var mid = Size / 2;
		float r = Mathf.Min(Size.X, Size.Y) / 2 - 4;
		DrawRect(new Rect2(Vector2.Zero, Size), new Color(0.01f, 0.05f, 0.03f, 0.92f));
		for (int ring = 1; ring <= 3; ring++)
			DrawArc(mid, r * ring / 3f, 0, Mathf.Tau, 64, Green with { A = ring == 3 ? 0.8f : 0.3f }, 1.5f, true);
		DrawLine(mid - new Vector2(r, 0), mid + new Vector2(r, 0), Green with { A = 0.2f });
		DrawLine(mid - new Vector2(0, r), mid + new Vector2(0, r), Green with { A = 0.2f });

		Shown = 0;
		if (World != null)
		{
			_contacts.Clear();
			World.RadarContacts(_contacts);
			foreach (var (local, size, kind) in _contacts)
			{
				var flat = new Vector2(local.X, local.Z); // forward is -Z, which is up the screen
				if (flat.Length() + size / 2 > Range || Mathf.Abs(local.Y) > Range)
					continue;
				Shown++;
				var at = mid + flat / Range * r;
				float level = 1f - 0.7f * Mathf.Min(Mathf.Abs(local.Y) / Range * 2f, 1f);
				switch (kind)
				{
					case Kind.Asteroid:
						DrawCircle(at, Mathf.Max(1.5f, size / Range * r * 0.5f), Green with { A = level });
						break;
					case Kind.Ship:
						DrawCircle(at, 4f, new Color(1f, 0.75f, 0.2f));
						break;
					case Kind.Drone:
						DrawCircle(at, 3.5f, new Color(0.3f, 0.8f, 1f));
						break;
					case Kind.Torpedo:
						DrawCircle(at, 2.5f, new Color(1f, 0.3f, 0.25f));
						break;
				}
			}
		}

		// Our own ship: an arrow pointing up.
		DrawColoredPolygon(new[] { mid + new Vector2(0, -8), mid + new Vector2(5, 6), mid + new Vector2(-5, 6) }, Colors.White);
		var font = ThemeDB.FallbackFont;
		DrawString(font, new Vector2(8, 18), $"RADAR  {Range:0} m", HorizontalAlignment.Left, -1, 14, Green);
	}
}
