using Chernobog.Gameplay;
using Godot;

namespace Chernobog.UI;

/// <summary>
/// A console screen of numbers and bars. The captain's computer shows the
/// ship's speed, heat and reactor output; the engine room station shows the
/// reactor's output and the heat, and how to change the output; a thruster's
/// screen shows its mix of matter and antimatter.
/// </summary>
public partial class StatusScreen : Control
{
	public enum Kind { Captain, Engineering, Mix }

	public World World { get; set; }
	public Kind Shows { get; set; }
	/// <summary>For a mix screen: which thruster (an index into Ship.ThrusterNames).</summary>
	public int Thruster { get; set; }

	private static readonly Color Ink = new(0.55f, 0.85f, 1f);
	private static readonly Color Hot = new(1f, 0.35f, 0.25f);
	private static readonly Color Warm = new(1f, 0.75f, 0.3f);

	public override void _Process(double delta) => QueueRedraw();

	public override void _Draw()
	{
		DrawRect(new Rect2(Vector2.Zero, Size), new Color(0.02f, 0.04f, 0.08f));
		if (World == null)
			return;
		if (Shows == Kind.Mix)
		{
			float anti = World.Mix(Thruster), matter = 100f - anti;
			var font = ThemeDB.FallbackFont;
			DrawString(font, new Vector2(24, 40), Ship.ThrusterNames[Thruster].ToUpper() + " THRUSTER   ·   FUEL MIX", HorizontalAlignment.Left, -1, 24, Colors.White);
			DrawLine(new Vector2(24, 54), new Vector2(Size.X - 24, 54), Ink with { A = 0.5f }, 2f);
			DrawString(font, new Vector2(24, 104), $"MATTER {matter:0} %", HorizontalAlignment.Left, -1, 30, Ink);
			DrawString(font, new Vector2(24, 104), $"ANTIMATTER {anti:0} %", HorizontalAlignment.Right, Size.X - 48, 30, Warm);
			var bar = new Rect2(24, 124, Size.X - 48, 44);
			float split = bar.Size.X * matter / 100f;
			DrawRect(new Rect2(bar.Position, new Vector2(split, bar.Size.Y)), Ink);
			DrawRect(new Rect2(bar.Position + new Vector2(split, 0), new Vector2(bar.Size.X - split, bar.Size.Y)), Warm);
			DrawLine(new Vector2(Size.X / 2, bar.Position.Y - 6), new Vector2(Size.X / 2, bar.End.Y + 6), Colors.White, 2f);
			DrawString(font, new Vector2(24, Size.Y - 24), "A more matter      D more antimatter", HorizontalAlignment.Left, -1, 20, Ink with { A = 0.7f });
			return;
		}
		float heat = World.Heat, output = World.ReactorOutput;
		var heatInk = heat >= 80f ? Hot : heat >= 60f ? Warm : Ink;
		if (Shows == Kind.Captain)
		{
			Title("SHIP STATUS");
			float speed = World.Ship.Velocity.Length();
			Row(0, "SPEED", $"{speed:0} m/s", speed / (World.Ship.TopSpeed * World.Ship.BoostFactor * 2f), Ink);
			Row(1, "HEAT", $"{heat:0} %", heat / 100f, heatInk);
			Row(2, "REACTOR", $"{output:0} MJ", output / World.MaxOutput, Ink);
		}
		else
		{
			Title("REACTOR");
			Row(0, "OUTPUT", $"{output:0} / {World.MaxOutput:0} MJ", output / World.MaxOutput, Ink);
			Row(1, "HEAT", $"{heat:0} %", heat / 100f, heatInk);
			Row(2, "THRUST", $"{World.Ship.Power * 100f:0} %", World.Ship.Power / (World.MaxOutput / World.NormalOutput), Ink);
			DrawString(ThemeDB.FallbackFont, new Vector2(24, Size.Y - 18), "W raise    S lower", HorizontalAlignment.Left, -1, 20, Ink with { A = 0.7f });
		}
	}

	private void Title(string text)
	{
		DrawString(ThemeDB.FallbackFont, new Vector2(24, 44), text, HorizontalAlignment.Left, -1, 30, Colors.White);
		DrawLine(new Vector2(24, 58), new Vector2(Size.X - 24, 58), Ink with { A = 0.5f }, 2f);
	}

	private void Row(int index, string label, string value, float fill, Color ink)
	{
		float top = 80 + index * 88;
		var font = ThemeDB.FallbackFont;
		DrawString(font, new Vector2(24, top + 22), label, HorizontalAlignment.Left, -1, 20, Ink with { A = 0.7f });
		DrawString(font, new Vector2(24, top + 22), value, HorizontalAlignment.Right, Size.X - 48, 28, ink);
		var bar = new Rect2(24, top + 36, Size.X - 48, 22);
		DrawRect(bar, ink with { A = 0.15f });
		DrawRect(new Rect2(bar.Position, new Vector2(bar.Size.X * Mathf.Clamp(fill, 0f, 1f), bar.Size.Y)), ink);
	}
}
