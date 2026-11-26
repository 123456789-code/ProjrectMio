using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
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

/// <summary>文件工具：领地内可直接读写删；领地外仅限只读（写入与删除严格锁定在 TerritoryRoot 内）。</summary>
public sealed class TerritoryToolProvider(MioConfiguration settings) : ToolProvider {
	private const int DEFAULT_READ_CHARS = 40_000;
	private const int MAX_READ_CHARS = 200_000;
	private const int MAX_LIST_ENTRIES = 500;
	private readonly Territory Area = new(settings);
	public override string Name => "documents";
	public override IReadOnlyList<ToolDefinition> GetTools() {
		return [
			Define("territory_list", "列出目录内容（默认领地内，也支持领地外只读；对方为 guest 时不要随意读取领地外目录）", "path?"),
			Define("territory_read", "读取文本文件（默认领地内，也支持领地外只读，超长自动截断；对方为 guest 时不要随意读取领地外文件）", "path max_chars?"),
			Define("territory_write", "写入领地内文件（仅限领地内）", "path text"),
			Define("territory_delete", "删除领地内文件（仅限领地内）", "path")
		];
	}

	private string ResolveReadPath(string? raw) {
		if (string.IsNullOrWhiteSpace(raw) || raw == ".") {
			return Area.Resolve(".");
		}
		return Path.IsPathRooted(raw) ? Path.GetFullPath(raw) : Path.GetFullPath(raw, Area.Root);
	}

	public override async Task<JsonNode?> InvokeAsync(string name, JsonObject arguments, CancellationToken cancellation_token) {
		switch (name) {
		case "territory_list": {
			string? raw = arguments.Optional("path");
			string path = ResolveReadPath(raw);
			if (string.IsNullOrWhiteSpace(raw) || raw == ".") {
				Directory.CreateDirectory(path);
			}
			var entries = new JsonArray();
			int total = 0;
			foreach (string entry in Directory.EnumerateFileSystemEntries(path)) {
				total++;
				if (entries.Count < MAX_LIST_ENTRIES) {
					entries.Add(JsonValue.Create(Path.GetFileName(entry)));
				}
			}
			if (total > MAX_LIST_ENTRIES) {
				entries.Add(JsonValue.Create($"... (目录已截断，仅返回前 {MAX_LIST_ENTRIES} 项，共 {total} 项)"));
			}
			return entries;
		}
		case "territory_read": {
			string path = ResolveReadPath(arguments.Required("path"));
			int max_chars = Math.Clamp(arguments.Number("max_chars") ?? DEFAULT_READ_CHARS, 500, MAX_READ_CHARS);
			long file_bytes = new FileInfo(path).Length;
			using var reader = new StreamReader(path);
			char[] buffer = new char[max_chars + 1];
			int read = 0;
			while (read < buffer.Length) {
				int chunk = await reader.ReadAsync(buffer.AsMemory(read, buffer.Length - read), cancellation_token);
				if (chunk == 0) {
					break;
				}
				read += chunk;
			}
			if (read > max_chars) {
				return new string(buffer, 0, max_chars) + $"\n\n[文件已截断：仅返回前 {max_chars} 字符，原文件共 {file_bytes} 字节]";
			}
			return new string(buffer, 0, read);
		}
		case "territory_write": {
			string path = Area.Resolve(arguments.Required("path"));
			Directory.CreateDirectory(Path.GetDirectoryName(path)!);
			await File.WriteAllTextAsync(path, arguments.Optional("text") ?? "", cancellation_token);
			return true;
		}
		case "territory_delete": {
			string path = Area.Resolve(arguments.Required("path"));
			File.Delete(path);
			return true;
		}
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
		return [Define("shell_exec", "在工作目录执行 shell 命令", "command cwd?", denied_roles: ["guest"])];
	}

	public override async Task<JsonNode?> InvokeAsync(string name, JsonObject arguments, CancellationToken cancellation_token) {
		if (TurnContext.Ambient.Value?.SpeakerRole == "guest") {
			throw new DomainError(403, "FORBIDDEN", "访客会话禁止执行 Shell 命令");
		}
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
		return await UtilityProcess.RunAsync(executable, cwd, BuildShellArgs(executable, command), cancellation_token);
	}

	private static string[] BuildShellArgs(string executable, string command) {
		string name_only = Path.GetFileNameWithoutExtension(executable).ToLowerInvariant();
		return name_only switch {
			"pwsh" or "powershell" => ["-NoProfile", "-NonInteractive", "-Command", command],
			"cmd" => ["/d", "/s", "/c", command],
			_ => ["-c", command]
		};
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
		return [Define("python_run", "在领地运行 Python", "code", denied_roles: ["guest"])];
	}
	public override Task<JsonNode?> InvokeAsync(string name, JsonObject arguments, CancellationToken cancellation_token) {
		if (TurnContext.Ambient.Value?.SpeakerRole == "guest") {
			throw new DomainError(403, "FORBIDDEN", "访客会话禁止执行 Python 代码");
		}
		string cwd = Area.Resolve(".");
		Directory.CreateDirectory(cwd);
		string executable = string.IsNullOrEmpty(settings.Tools.PythonInterpreter) ? OperatingSystem.IsWindows() ? "python" : "python3" : settings.Tools.PythonInterpreter;
		return UtilityProcess.RunAsync(executable, cwd, ["-c", arguments.Required("code")], cancellation_token);
	}
}

/// <summary>网页抓取工具，限额流式读取指定 URL 的文本内容，防止超大页面撑爆上下文。</summary>
public sealed class WebToolProvider(HttpClient client) : ToolProvider {
	private const int DEFAULT_MAX_CHARS = 20_000;
	private const int HARD_MAX_CHARS = 100_000;
	private const int MAX_READ_BYTES = 512 * 1024;
	private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(25);
	private static readonly Regex MetaCharset = new(@"<meta\b[^>]*\bcharset\s*=\s*[""']?\s*([a-zA-Z0-9_\-]+)", RegexOptions.IgnoreCase | RegexOptions.Compiled);

	static WebToolProvider() {
		Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
	}

	public override string Name => "web_search";
	public override IReadOnlyList<ToolDefinition> GetTools() {
		return [Define("web_fetch", "读取网页文本内容（自动限额截断）", "url max_chars?")];
	}
	public override async Task<JsonNode?> InvokeAsync(string name, JsonObject arguments, CancellationToken cancellation_token) {
		string raw_url = arguments.Required("url");
		if (!Uri.TryCreate(raw_url, UriKind.Absolute, out Uri? uri) || uri.Scheme is not ("http" or "https")) {
			throw DomainError.Invalid("仅支持 http 或 https 链接");
		}
		int max_chars = Math.Clamp(arguments.Number("max_chars") ?? DEFAULT_MAX_CHARS, 500, HARD_MAX_CHARS);
		using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation_token);
		timeout.CancelAfter(RequestTimeout);
		using var request = new HttpRequestMessage(HttpMethod.Get, uri);
		using HttpResponseMessage response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
		response.EnsureSuccessStatusCode();
		string? media_type = response.Content.Headers.ContentType?.MediaType;
		if (!IsTextualMediaType(media_type)) {
			long? length = response.Content.Headers.ContentLength;
			return $"不支持直接读取非文本内容（Content-Type: {media_type}，大小: {(length.HasValue ? length.Value + " 字节" : "未知")}）";
		}
		using Stream stream = await response.Content.ReadAsStreamAsync(timeout.Token);
		using var buffer = new MemoryStream();
		byte[] chunk = new byte[16 * 1024];
		bool truncated_bytes = false;
		while (true) {
			int remaining = MAX_READ_BYTES - (int)buffer.Length;
			int to_read = remaining > 0 ? Math.Min(chunk.Length, remaining) : 1;
			int read = await stream.ReadAsync(chunk.AsMemory(0, to_read), timeout.Token);
			if (read == 0) {
				break;
			}
			if (remaining <= 0) {
				truncated_bytes = true;
				break;
			}
			buffer.Write(chunk, 0, read);
		}
		ReadOnlySpan<byte> payload = buffer.GetBuffer().AsSpan(0, (int)buffer.Length);
		Encoding encoding = ResolveEncoding(response.Content.Headers.ContentType?.CharSet, payload);
		string text = encoding.GetString(payload);
		bool truncated_chars = text.Length > max_chars;
		if (truncated_chars) {
			text = text[..max_chars];
		}
		if (truncated_bytes || truncated_chars) {
			text += $"\n\n[网页内容已截断：仅返回前 {text.Length} 字符]";
		}
		return text;
	}

	private static bool IsTextualMediaType(string? media_type) {
		if (string.IsNullOrWhiteSpace(media_type)) {
			return true;
		}
		return media_type.StartsWith("text/", StringComparison.OrdinalIgnoreCase)
			|| media_type.Equals("application/json", StringComparison.OrdinalIgnoreCase)
			|| media_type.Equals("application/xml", StringComparison.OrdinalIgnoreCase)
			|| media_type.Equals("application/xhtml+xml", StringComparison.OrdinalIgnoreCase)
			|| media_type.Equals("application/javascript", StringComparison.OrdinalIgnoreCase)
			|| media_type.Equals("application/x-javascript", StringComparison.OrdinalIgnoreCase)
			|| media_type.EndsWith("+json", StringComparison.OrdinalIgnoreCase)
			|| media_type.EndsWith("+xml", StringComparison.OrdinalIgnoreCase);
	}

	private static Encoding ResolveEncoding(string? header_charset, ReadOnlySpan<byte> payload) {
		string? charset = header_charset?.Trim().Trim('"', '\'');
		if (string.IsNullOrWhiteSpace(charset) && payload.Length > 0) {
			string head = Encoding.ASCII.GetString(payload[..Math.Min(payload.Length, 4096)]);
			Match match = MetaCharset.Match(head);
			if (match.Success) {
				charset = match.Groups[1].Value.Trim();
			}
		}
		if (!string.IsNullOrWhiteSpace(charset)) {
			string normalized = charset.ToLowerInvariant() switch {
				"gb2312" or "gb_2312" or "gb_2312-80" or "gbk" or "x-gbk" or "csgb2312" => "gb18030",
				string other => other
			};
			try {
				return Encoding.GetEncoding(normalized);
			}
			catch (ArgumentException) { }
		}
		return Encoding.UTF8;
	}
}
