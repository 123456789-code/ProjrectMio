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
	public EngineOptions Engine { get; init; } = new();
	public ToolOptions Tools { get; init; } = new();

	/// <summary>查找角色设定参考图路径及 MIME 类型（优先状态目录，其次前端静态资源）。</summary>
	public (string Path, string MimeType)? FindReferenceImage(string state_directory) {
		string? path = new[] {
			Path.Combine(state_directory, "persona-reference.png"),
			Path.Combine(state_directory, "mio-full.jpg"),
			Path.Combine(Path.GetFullPath(WebDistPath), "assets", "mio-full.jpg")
		}.FirstOrDefault(File.Exists);
		if (path is null) {
			return null;
		}
		string mime = Path.GetExtension(path).Equals(".png", StringComparison.OrdinalIgnoreCase) ? "image/png" : "image/jpeg";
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
	public string? DeepSeekApiBaseUrl { get; init; }
	public string? DeepSeekApiKeyEnv { get; init; }
}

/// <summary>本地辅助工具（Python、Shell）的可执行文件路径配置。</summary>
public sealed class ToolOptions {
	public string? PythonInterpreter { get; init; }
	public string? ShellExecutable { get; init; }
}
