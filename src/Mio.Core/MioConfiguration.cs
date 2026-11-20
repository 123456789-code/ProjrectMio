namespace Mio.Core;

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
}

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

public sealed class ToolOptions {
	public string? PythonInterpreter { get; init; }
	public string? ShellExecutable { get; init; }
}
