using Microsoft.Win32;

namespace Mio.Desktop.Services;

/// <summary>Windows 开机自启注册表管理（HKCU\...\Run）：支持关闭、静默启动、弹出窗口三选一。</summary>
public static class AutoStartManager {
	private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
	private const string ValueName = "ProjectMioDesktop";

	public static AutoStartMode ReadCurrentMode() {
		try {
			using RegistryKey? key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: false);
			string? raw = key?.GetValue(ValueName) as string;
			if (string.IsNullOrWhiteSpace(raw)) {
				return AutoStartMode.Off;
			}
			return raw.Contains("--silent", StringComparison.OrdinalIgnoreCase)
				? AutoStartMode.Silent
				: AutoStartMode.ShowWindow;
		}
		catch {
			return AutoStartMode.Off;
		}
	}

	public static void ApplyMode(AutoStartMode mode, string? configPath = null) {
		using RegistryKey? key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: true)
			?? Registry.CurrentUser.CreateSubKey(RunKeyPath, writable: true);
		if (key is null) {
			return;
		}

		if (mode == AutoStartMode.Off) {
			key.DeleteValue(ValueName, throwOnMissingValue: false);
			return;
		}

		string? exePath = Environment.ProcessPath;
		if (string.IsNullOrWhiteSpace(exePath)) {
			throw new InvalidOperationException("无法获取当前桌面端可执行文件路径。");
		}

		var parts = new List<string> { $"\"{exePath}\"" };
		if (!string.IsNullOrWhiteSpace(configPath)) {
			parts.Add($"\"{configPath}\"");
		}
		if (mode == AutoStartMode.Silent) {
			parts.Add("--silent");
		}

		key.SetValue(ValueName, string.Join(' ', parts), RegistryValueKind.String);
	}
}
