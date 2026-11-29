using System.Text.Json;
using System.Text.Json.Serialization;

namespace Mio.Desktop.Services;

public enum AutoStartMode {
	Off,
	Silent,
	ShowWindow
}

public sealed class DesktopSettings {
	private static readonly JsonSerializerOptions JsonOptions = new() {
		WriteIndented = true,
		Converters = { new JsonStringEnumConverter() }
	};

	public AutoStartMode AutoStart { get; set; } = AutoStartMode.Off;
	public string Appearance { get; set; } = "System";
	public string Accent { get; set; } = "Blue";
	public bool NotificationsEnabled { get; set; } = true;
	public bool NotificationSoundEnabled { get; set; } = true;
	public bool AlwaysOnTop { get; set; }
	public bool SidebarOpen { get; set; } = true;

	private static string GetSettingsPath() {
		string dir = Path.Combine(
			Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
			"ProjectMio");
		Directory.CreateDirectory(dir);
		return Path.Combine(dir, "desktop-settings.json");
	}

	public static DesktopSettings Load() {
		try {
			string path = GetSettingsPath();
			if (File.Exists(path)) {
				DesktopSettings? loaded = JsonSerializer.Deserialize<DesktopSettings>(File.ReadAllText(path), JsonOptions);
				if (loaded is not null) {
					return loaded;
				}
			}
		}
		catch {
			// Fall back to default settings if corrupted.
		}
		return new DesktopSettings();
	}

	public void Save() {
		try {
			string path = GetSettingsPath();
			File.WriteAllText(path, JsonSerializer.Serialize(this, JsonOptions));
		}
		catch {
			// Ignore disk write failure.
		}
	}
}
