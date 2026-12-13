using System;
using Chernobog.Gameplay;
using Godot;

namespace Chernobog.UI;

/// <summary>
/// F3 panel for fast tuning while playing: ship top speed, boost and turn
/// rate, plus frame rate. Any player can change a value; the host applies it
/// and sends it to everyone (see World.RequestTuning), so every copy of the
/// ship flies the same. The brightness slider is this player's picture only.
/// </summary>
public partial class DebugMenu : PanelContainer
{
	/// <summary>Called with (top speed, boost factor, turn rate) when a slider moves.</summary>
	public Action<float, float, float> Changed;
	/// <summary>Called with how bright to draw the whole picture (1 is normal) when that slider moves.</summary>
	public Action<float> Brightness;

	private Ship _ship;
	private Label _stats;
	private HSlider _speed, _boost, _turn;
	private bool _updating;

	public void Init(Ship ship)
	{
		_ship = ship;
		Visible = false;
		MouseFilter = MouseFilterEnum.Stop;
		SetAnchorsPreset(LayoutPreset.TopRight);
		GrowHorizontal = GrowDirection.Begin;
		OffsetLeft = -340;
		OffsetTop = 10;
		OffsetRight = -10;
		var style = new StyleBoxFlat { BgColor = new Color(0.05f, 0.06f, 0.08f, 0.85f) };
		style.SetContentMarginAll(12);
		style.SetCornerRadiusAll(4);
		AddThemeStyleboxOverride("panel", style);

		var box = new VBoxContainer();
		box.AddThemeConstantOverride("separation", 6);
		AddChild(box);
		box.AddChild(new Label { Text = "Debug (F3 to close)" });
		_stats = new Label();
		box.AddChild(_stats);
		_speed = AddSlider(box, "Top speed (m/s)", 5, 400, 5);
		_boost = AddSlider(box, "Boost ×", 1, 10, 0.5);
		_turn = AddSlider(box, "Turn rate (rad/s)", 0.1, 4, 0.05);
		var brightTitle = new Label { Text = "Brightness ×: 1" };
		box.AddChild(brightTitle);
		var bright = new HSlider { Name = "Brightness", MinValue = 0.2, MaxValue = 3, Step = 0.05, Value = 1, CustomMinimumSize = new Vector2(300, 0) };
		bright.ValueChanged += v =>
		{
			brightTitle.Text = $"Brightness ×: {v:0.##}";
			Brightness?.Invoke((float)v);
		};
		box.AddChild(bright);
		var reset = new Button { Text = "Reset to defaults" };
		reset.Pressed += () => bright.Value = 1;
		reset.Pressed += () => Changed?.Invoke(Ship.DefaultAcceleration / Ship.Drag, Ship.DefaultBoostFactor, Ship.DefaultMaxTurnRate);
		box.AddChild(reset);
		Refresh();
	}

	private HSlider AddSlider(VBoxContainer box, string title, double min, double max, double step)
	{
		var label = new Label();
		box.AddChild(label);
		var slider = new HSlider { MinValue = min, MaxValue = max, Step = step, CustomMinimumSize = new Vector2(300, 0) };
		slider.ValueChanged += v =>
		{
			label.Text = $"{title}: {v:0.##}";
			if (!_updating)
				Changed?.Invoke((float)_speed.Value, (float)_boost.Value, (float)_turn.Value);
		};
		box.AddChild(slider);
		label.Text = title;
		return slider;
	}

	/// <summary>Shows the ship's current tuning (after the host sends a change).</summary>
	public void Refresh()
	{
		if (_ship == null)
			return;
		_updating = true;
		_speed.SetValueNoSignal(_ship.TopSpeed);
		_boost.SetValueNoSignal(_ship.BoostFactor);
		_turn.SetValueNoSignal(_ship.MaxTurnRate);
		// SetValueNoSignal skips the label update: refresh the labels by hand.
		foreach (var s in new[] { _speed, _boost, _turn })
			s.EmitSignal(Godot.Range.SignalName.ValueChanged, s.Value);
		_updating = false;
	}

	public override void _Process(double delta)
	{
		if (!Visible)
			return;
		_stats.Text = $"FPS {Engine.GetFramesPerSecond():0}   ·   Speed {_ship.Velocity.Length():0} m/s\n" +
			$"Max speed {_ship.TopSpeed:0} m/s, {_ship.TopSpeed * _ship.BoostFactor:0} m/s boosting";
	}
}
