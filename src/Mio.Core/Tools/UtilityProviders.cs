using System.Diagnostics;
using System.Text.Json.Nodes;
using Mio.Core.Chat;
using Mio.Core.Domain;
using Mio.Core.Plugins;
using Mio.Core.Security;
using Mio.Core.Storage;

namespace Mio.Core.Tools;

/// <summary>领地路径安全守卫，限制文件操作在 TerritoryRoot 内且禁止路径穿越和符号链接逃逸。</summary>
internal sealed class Territory(MioConfiguration settings) {
	public string Root => Path.GetFullPath(settings.TerritoryRoot ?? throw DomainError.Invalid("未配置 TerritoryRoot"));

	public bool Contains(string full) {
		string relative = Path.GetRelativePath(Root, full);
		return relative != ".." && !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal) && !Path.IsPathRooted(relative);
	}

	public string Resolve(string path) {
		string full = Path.GetFullPath(path, Root);
		if (!Contains(full) || path.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).Contains("..")) {
			throw DomainError.Forbidden();
		}
		for (string? part = full; part is not null; part = Path.GetDirectoryName(part)) {
			var entry = new FileInfo(part);
			if (entry.LinkTarget is not null || ((File.Exists(part) || Directory.Exists(part)) && File.GetAttributes(part).HasFlag(FileAttributes.ReparsePoint))) {
				throw DomainError.Forbidden();
			}
		}
		return full;
	}
}

/// <summary>领地文件工具，允许澪在自己的领地目录内列出、读写和删除文件。</summary>
public sealed class TerritoryToolProvider(MioConfiguration settings) : ToolProvider {
	private readonly Territory Area = new(settings);
	public override string Name => "documents";
	public override IReadOnlyList<ToolDefinition> GetTools() {
		return [Define("territory_list", "列出领地目录", "path?"), Define("territory_read", "读取领地文件", "path"), Define("territory_write", "写入领地文件", "path text"), Define("territory_delete", "删除领地文件", "path")];
	}

	public override async Task<JsonNode?> InvokeAsync(string name, JsonObject arguments, CancellationToken cancellation_token) {
		string path = Area.Resolve(arguments.Optional("path") ?? ".");
		switch (name) {
		case "territory_list":
			Directory.CreateDirectory(Area.Resolve("."));
			return new JsonArray([.. Directory.EnumerateFileSystemEntries(path).Select(entry => JsonValue.Create(Path.GetFileName(entry)))]);
		case "territory_read":
			return await File.ReadAllTextAsync(path, cancellation_token);
		case "territory_write":
			Directory.CreateDirectory(Path.GetDirectoryName(path)!);
			await File.WriteAllTextAsync(path, arguments.Optional("text") ?? "", cancellation_token);
			return true;
		case "territory_delete":
			File.Delete(path);
			return true;
		default:
			throw DomainError.Missing();
		}
	}
}

/// <summary>本地命令行子进程执行器。</summary>
internal static class UtilityProcess {
	public static async Task<JsonNode?> RunAsync(string executable, string cwd, string[] args, CancellationToken token) {
		var start = new ProcessStartInfo(executable) { WorkingDirectory = cwd, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true, CreateNoWindow = true };
		foreach (string arg in args) {
			start.ArgumentList.Add(arg);
		}
		using Process process = Process.Start(start)!;
		process.StandardInput.Close();
		Task<string> output = process.StandardOutput.ReadToEndAsync(token);
		Task<string> error = process.StandardError.ReadToEndAsync(token);
		try {
			await process.WaitForExitAsync(token);
		}
		catch (OperationCanceledException) {
			if (!process.HasExited) {
				process.Kill(true);
			}
			throw;
		}
		return new JsonObject { ["exit_code"] = process.ExitCode, ["stdout"] = await output, ["stderr"] = await error };
	}
}

/// <summary>Shell 执行工具：在领地内直接运行，越出领地目录时需先经过管理员审批。</summary>
public sealed class ShellToolProvider(MioConfiguration settings, Database db, ApprovalService approvals) : ToolProvider {
	private readonly Territory Area = new(settings);
	public override string Name => "shell_exec";
	public override IReadOnlyList<ToolDefinition> GetTools() {
		return [Define("shell_exec", "在工作目录执行 shell 命令", "command cwd?")];
	}

	public override async Task<JsonNode?> InvokeAsync(string name, JsonObject arguments, CancellationToken cancellation_token) {
		string path = arguments.Optional("cwd") ?? ".";
		string cwd = Path.IsPathRooted(path) ? Path.GetFullPath(path) : Path.GetFullPath(path, Area.Root);
		if (settings.TerritoryRoot is not null && Area.Contains(cwd)) {
			Directory.CreateDirectory(Area.Resolve(cwd));
		}
		else {
			TurnContext turn = TurnContext.Current;
			JsonObject approval = approvals.Request(turn.TraceId, name, arguments, arguments.Required("command"), cwd, false, db.Clock.GetUtcNow().AddMinutes(10));
			if (approval.Required("status") == "pending") {
				turn.Sink.ConversationEvent("mio.status", turn.ConversationId, new { turn.ConversationId, State = "waiting_approval", Detail = name, turn.TraceId });
			}
			if (!await approvals.WaitForResolutionAsync(approval.Required("approval_id"), cancellation_token)) {
				throw DomainError.Forbidden();
			}
		}
		string executable = string.IsNullOrEmpty(settings.Tools.ShellExecutable) ? DefaultShell() : settings.Tools.ShellExecutable;
		string command = arguments.Required("command");
		string name_only = Path.GetFileNameWithoutExtension(executable);
		bool is_powershell = name_only.Equals("pwsh", StringComparison.OrdinalIgnoreCase) || name_only.Equals("powershell", StringComparison.OrdinalIgnoreCase);
		return await UtilityProcess.RunAsync(executable, cwd, is_powershell ? ["-NoProfile", "-NonInteractive", "-Command", command] : ["-c", command], cancellation_token);
	}

	private static string DefaultShell() {
		if (!OperatingSystem.IsWindows()) {
			return "bash";
		}
		string path_env = Environment.GetEnvironmentVariable("PATH") ?? "";
		bool has_pwsh = path_env.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries).Any(dir => File.Exists(Path.Combine(dir, "pwsh.exe")));
		return has_pwsh ? "pwsh" : "powershell";
	}
}

/// <summary>Python 代码执行工具（固定以领地为工作目录）。</summary>
public sealed class PythonToolProvider(MioConfiguration settings) : ToolProvider {
	private readonly Territory Area = new(settings);
	public override string Name => "python_exec";
	public override IReadOnlyList<ToolDefinition> GetTools() {
		return [Define("python_run", "在领地运行 Python", "code")];
	}
	public override Task<JsonNode?> InvokeAsync(string name, JsonObject arguments, CancellationToken cancellation_token) {
		string cwd = Area.Resolve(".");
		Directory.CreateDirectory(cwd);
		string executable = string.IsNullOrEmpty(settings.Tools.PythonInterpreter) ? OperatingSystem.IsWindows() ? "python" : "python3" : settings.Tools.PythonInterpreter;
		return UtilityProcess.RunAsync(executable, cwd, ["-c", arguments.Required("code")], cancellation_token);
	}
}

/// <summary>网页抓取工具，读取指定 URL 的文本内容。</summary>
public sealed class WebToolProvider(HttpClient client) : ToolProvider {
	public override string Name => "web_search";
	public override IReadOnlyList<ToolDefinition> GetTools() {
		return [Define("web_fetch", "读取网页内容", "url")];
	}
	public override async Task<JsonNode?> InvokeAsync(string name, JsonObject arguments, CancellationToken cancellation_token) {
		return await client.GetStringAsync(arguments.Required("url"), cancellation_token);
	}
}
