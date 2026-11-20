using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Mio.Tray;

/// <summary>Windows 桌面托盘程序入口，单实例运行：首次启动拉起托盘与宿主，重复打开直接拉起浏览器。</summary>
internal static class Program {
	[STAThread]
	private static void Main(string[] args) {
		ApplicationConfiguration.Initialize();
		try {
			string path = args.Length > 0 ? Path.GetFullPath(args[0]) : FindConfig();
			string directory = Path.GetDirectoryName(path)!;
			TraySettings settings = JsonSerializer.Deserialize<TraySettings>(File.ReadAllText(path), new JsonSerializerOptions { PropertyNameCaseInsensitive = true })!;
			string state = Path.TrimEndingDirectorySeparator(Path.GetFullPath(settings.StateDirectory, directory));
			string key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(state.ToUpperInvariant())));
			using var mutex = new Mutex(true, "Mio.Tray." + key, out bool first);
			int port = new Uri(settings.ListenUrl).Port;
			if (first) {
				string? public_url = settings.PublicOrigins.FirstOrDefault(origin => !string.IsNullOrWhiteSpace(origin));
				using var tray = new TrayApplication(path, state, port, public_url, settings.TerritoryRoot);
				Application.Run(tray);
			}
			else {
				TrayApplication.OpenBrowserAsync(state, port).GetAwaiter().GetResult();
			}
		}
		catch (Exception error) {
			MessageBox.Show(error.Message, "御坂澪 · ProjectMio", MessageBoxButtons.OK, MessageBoxIcon.Warning);
		}
	}

	private static string FindConfig() {
		for (DirectoryInfo? directory = new(AppContext.BaseDirectory); directory is not null; directory = directory.Parent) {
			string path = Path.Combine(directory.FullName, "mio.local.json");
			if (File.Exists(path)) {
				return path;
			}
		}
		throw new FileNotFoundException("找不到 mio.local.json");
	}

	/// <summary>托盘启动用到的最小配置项（仅需监听端口、状态目录和快捷入口路径）。</summary>
	private sealed class TraySettings {
		public string ListenUrl { get; init; } = "http://127.0.0.1:18765";
		public string StateDirectory { get; init; } = "runtime";
		public string[] PublicOrigins { get; init; } = [];
		public string? TerritoryRoot { get; init; }
	}
}
