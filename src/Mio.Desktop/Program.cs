using System.IO.Pipes;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Avalonia;
using Mio.Desktop.Services;
using TKCode.Arc;

namespace Mio.Desktop;

internal static class Program {
	internal static HostConfigInfo? ResolvedConfig { get; private set; }
	internal static bool StartSilent { get; private set; }
	internal static string? InstancePipeName { get; private set; }

	[STAThread]
	public static void Main(string[] args) {
		StartSilent = args.Any(a => string.Equals(a, "--silent", StringComparison.OrdinalIgnoreCase));
		string? explicitConfig = args.FirstOrDefault(a => !a.StartsWith("--", StringComparison.Ordinal));

		string configPath = !string.IsNullOrWhiteSpace(explicitConfig)
			? Path.GetFullPath(explicitConfig)
			: FindConfig();
		string directory = Path.GetDirectoryName(configPath)!;
		LocalConfigDto dto = JsonSerializer.Deserialize<LocalConfigDto>(
			File.ReadAllText(configPath),
			new JsonSerializerOptions { PropertyNameCaseInsensitive = true }) ?? new LocalConfigDto();

		string stateDir = Path.TrimEndingDirectorySeparator(Path.GetFullPath(dto.StateDirectory, directory));
		int port = new Uri(dto.ListenUrl).Port;
		string? publicUrl = dto.PublicOrigins.FirstOrDefault(o => !string.IsNullOrWhiteSpace(o));

		ResolvedConfig = new HostConfigInfo {
			ConfigPath = configPath,
			StateDirectory = stateDir,
			Port = port,
			PublicUrl = publicUrl,
			TerritoryRoot = dto.TerritoryRoot
		};

		string key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(stateDir.ToUpperInvariant())));
		InstancePipeName = "Mio.Desktop.Pipe." + key;

		using var mutex = new Mutex(true, "Mio.Desktop." + key, out bool first);
		if (!first) {
			SignalExistingInstance(InstancePipeName);
			return;
		}

		BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
	}

	public static AppBuilder BuildAvaloniaApp() =>
		AppBuilder.Configure<App>()
			.UsePlatformDetect()
			.LogToTrace()
			.UseArc(arc => arc
				.UseArcControls()
				.UseArcMarkdown()
				.UseArcHighlighting()
				.WithTheme(t => t.Appearance(ArcAppearance.System).Accent(ArcAccentPreset.Blue)));

	private static void SignalExistingInstance(string pipeName) {
		try {
			using var client = new NamedPipeClientStream(".", pipeName, PipeDirection.Out);
			client.Connect(1500);
			using var writer = new StreamWriter(client, Encoding.UTF8) { AutoFlush = true };
			writer.WriteLine("SHOW");
		}
		catch {
			// Ignore if existing instance is closing.
		}
	}

	private static string FindConfig() {
		for (DirectoryInfo? dir = new(AppContext.BaseDirectory); dir is not null; dir = dir.Parent) {
			string path = Path.Combine(dir.FullName, "mio.local.json");
			if (File.Exists(path)) {
				return path;
			}
			// Worktree fallback: check sibling ProjrectMio directory when running from ProjrectMio-arc.
			string sibling = Path.Combine(dir.FullName, "ProjrectMio", "mio.local.json");
			if (File.Exists(sibling)) {
				return sibling;
			}
		}
		throw new FileNotFoundException("找不到 mio.local.json，请在启动参数中指定配置文件路径。");
	}

	private sealed class LocalConfigDto {
		public string ListenUrl { get; init; } = "http://127.0.0.1:18765";
		public string StateDirectory { get; init; } = "runtime";
		public string[] PublicOrigins { get; init; } = [];
		public string? TerritoryRoot { get; init; }
	}
}
