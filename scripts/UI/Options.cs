using Godot;

namespace Chernobog.UI;

/// <summary>
/// The player's own settings, kept in user://settings.cfg, and the small
/// options menu that changes them. For now: fullscreen or windowed.
/// </summary>
public static class Options
{
	private const string SettingsPath = "user://settings.cfg";

	public static bool Fullscreen
	{
		get => DisplayServer.WindowGetMode() is DisplayServer.WindowMode.Fullscreen or DisplayServer.WindowMode.ExclusiveFullscreen;
		set
		{
			if (DisplayServer.GetName() != "headless")
				DisplayServer.WindowSetMode(value ? DisplayServer.WindowMode.Fullscreen : DisplayServer.WindowMode.Windowed);
			var cfg = new ConfigFile();
			cfg.Load(SettingsPath);
			cfg.SetValue("video", "fullscreen", value);
			cfg.Save(SettingsPath);
		}
	}

	/// <summary>At startup: puts the window the way the player left it. Scripted tests always run windowed.</summary>
	public static void ApplySaved()
	{
		if (DisplayServer.GetName() == "headless")
			return;
		foreach (var arg in OS.GetCmdlineUserArgs())
			if (arg.StartsWith("--autotest"))
				return;
		var cfg = new ConfigFile();
		cfg.Load(SettingsPath);
		if (cfg.GetValue("video", "fullscreen", false).AsBool() && !Fullscreen)
			DisplayServer.WindowSetMode(DisplayServer.WindowMode.Fullscreen);
	}

	/// <summary>The options menu: a column of settings and a Back button that calls <paramref name="back"/>.</summary>
	public static VBoxContainer BuildMenu(System.Action back, bool darkText)
	{
		var box = new VBoxContainer { Name = "Options", Visible = false, CustomMinimumSize = new Vector2(260, 0) };
		box.AddThemeConstantOverride("separation", 10);
		var title = new Label { Text = "Options", HorizontalAlignment = HorizontalAlignment.Center };
		title.AddThemeFontSizeOverride("font_size", 24);
		if (darkText)
			title.Modulate = new Color(0.1f, 0.1f, 0.1f);
		box.AddChild(title);

		var fullscreen = new Button { Name = "Fullscreen", CustomMinimumSize = new Vector2(0, 36) };
		void Show() => fullscreen.Text = Fullscreen ? "Display: fullscreen" : "Display: windowed";
		fullscreen.Pressed += () =>
		{
			Fullscreen = !Fullscreen;
			Show();
		};
		box.VisibilityChanged += Show;
		Show();
		box.AddChild(fullscreen);

		var done = new Button { Name = "Back", Text = "Back", CustomMinimumSize = new Vector2(0, 36) };
		done.Pressed += back;
		box.AddChild(done);
		return box;
	}
}
