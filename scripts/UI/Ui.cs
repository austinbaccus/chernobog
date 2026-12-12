using Godot;

namespace Chernobog.UI;

/// <summary>Small helpers for building plain menu screens in code.</summary>
public static class Ui
{
	public static VBoxContainer CenteredPanel(Control root, float width)
	{
		root.SetAnchorsPreset(Control.LayoutPreset.FullRect);
		var bg = new ColorRect { Color = new Color(0.9f, 0.9f, 0.9f) };
		bg.SetAnchorsPreset(Control.LayoutPreset.FullRect);
		root.AddChild(bg);
		var center = new CenterContainer();
		center.SetAnchorsPreset(Control.LayoutPreset.FullRect);
		root.AddChild(center);
		var panel = new PanelContainer();
		var style = new StyleBoxFlat
		{
			BgColor = new Color(0.97f, 0.97f, 0.97f),
			BorderColor = new Color(0.2f, 0.2f, 0.2f),
		};
		style.SetBorderWidthAll(2);
		style.SetContentMarginAll(20);
		panel.AddThemeStyleboxOverride("panel", style);
		center.AddChild(panel);
		var box = new VBoxContainer { CustomMinimumSize = new Vector2(width, 0) };
		box.AddThemeConstantOverride("separation", 10);
		panel.AddChild(box);
		return box;
	}

	public static Label Label(Control parent, string text, int size = 0, bool center = false, float alpha = 1f)
	{
		var l = new Label
		{
			Text = text,
			AutowrapMode = TextServer.AutowrapMode.WordSmart,
			HorizontalAlignment = center ? HorizontalAlignment.Center : HorizontalAlignment.Left,
			Modulate = new Color(0.1f, 0.1f, 0.1f, alpha),
		};
		if (size > 0)
			l.AddThemeFontSizeOverride("font_size", size);
		parent.AddChild(l);
		return l;
	}

	public static Button Button(Control parent, string text, string name = null)
	{
		var b = new Button { Text = text, CustomMinimumSize = new Vector2(0, 36) };
		if (name != null)
			b.Name = name;
		parent.AddChild(b);
		return b;
	}

	public static LineEdit Field(Control parent, string label, string value, string name)
	{
		var row = new HBoxContainer();
		parent.AddChild(row);
		var l = Label(row, label);
		l.CustomMinimumSize = new Vector2(90, 0);
		l.AutowrapMode = TextServer.AutowrapMode.Off;
		var e = new LineEdit { Text = value, Name = name, SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
		row.AddChild(e);
		return e;
	}
}
