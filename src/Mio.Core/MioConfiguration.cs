namespace Mio.Core;

/// <summary>ProjectMio 宿主全局配置（支持 appsettings/mio.local.json 与 MIO_ 环境变量覆盖）。</summary>
public sealed class MioConfiguration {
	public string[] PluginAssemblies { get; init; } = [];
	public string ListenUrl { get; init; } = "http://127.0.0.1:18765";
	public string[] PublicOrigins { get; init; } = [];
	public bool TrustForwardedHeaders { get; init; }
	public string StateDirectory { get; init; } = "runtime";
	public string? TerritoryRoot { get; init; }
	public string WebDistPath { get; init; } = Path.Combine("web", "dist");
	public string TimeZone { get; init; } = "Asia/Shanghai";
	public string? ReferenceImagePath { get; init; }
	public EngineOptions Engine { get; init; } = new();
	public ToolOptions Tools { get; init; } = new();

	private static readonly Dictionary<string, string> ImageMimeByExt = new(StringComparer.OrdinalIgnoreCase) {
		[".png"] = "image/png",
		[".jpg"] = "image/jpeg",
		[".jpeg"] = "image/jpeg",
		[".webp"] = "image/webp",
		[".gif"] = "image/gif"
	};

	/// <summary>查找角色设定参考图路径及 MIME 类型（优先显式配置，其次状态目录与静态资源目录）。</summary>
	public (string Path, string MimeType)? FindReferenceImage(string state_directory) {
		List<string> candidates = [];
		if (!string.IsNullOrWhiteSpace(ReferenceImagePath)) {
			candidates.Add(Path.GetFullPath(ReferenceImagePath));
		}
		candidates.Add(Path.Combine(state_directory, "persona-reference.png"));
		candidates.Add(Path.Combine(state_directory, "mio-full.jpg"));
		candidates.Add(Path.Combine(Path.GetFullPath(WebDistPath), "assets", "mio-full.jpg"));
		string? path = candidates.FirstOrDefault(File.Exists);
		if (path is null) {
			return null;
		}
		string mime = ImageMimeByExt.GetValueOrDefault(Path.GetExtension(path), "application/octet-stream");
		return (path, mime);
	}
}

/// <summary>大模型引擎连接配置（dsh-acp 或直连 DeepSeek API）。</summary>
public sealed class EngineOptions {
	public string Provider { get; init; } = "dsh-acp";
	public string DshProvider { get; init; } = "deepseek-account";
	public string? DshExecutable { get; init; }
	public string[] DshArguments { get; init; } = [];
	public bool ElectronLauncher { get; init; }
	public string? Model { get; init; }
	public string PersonaPrefix { get; init; } = "你是御坂澪。";
	public string[] DshDisabledModules { get; init; } = [
		"tool-plugin-manager", "tool-working-directory", "tool-bash", "tool-pwsh", "tool-jobs",
		"tool-fs", "tool-fs-search", "agent-instructions", "tool-skill", "tool-subagent-control",
		"tool-subagent", "tool-subagent-fork", "tool-workflow", "tool-goal", "tool-web",
		"tool-executor-ptc", "plan-mode"
	];
	public string? DeepSeekApiBaseUrl { get; init; }
	public string? DeepSeekApiKeyEnv { get; init; }
}

/// <summary>本地辅助工具（Python、Shell）的可执行文件路径配置。</summary>
public sealed class ToolOptions {
	public string? PythonInterpreter { get; init; }
	public string? ShellExecutable { get; init; }
}
