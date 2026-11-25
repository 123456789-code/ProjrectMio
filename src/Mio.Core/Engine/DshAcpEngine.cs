using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Mio.Core.Domain;
using Mio.Core.Security;
using Mio.Core.Storage;
using Mio.Core.Tools;

namespace Mio.Core.Engine;

/// <summary>基于 DSH ACP 协议的模型引擎，通过子进程标准输入输出与后端通信并桥接工具审批。</summary>
public sealed class DshAcpEngine(Database db, MioConfiguration settings, ApprovalService approvals, Func<TurnRequest, JsonObject> bridge, Action<string> release) : IAgentEngine {
	private static readonly JsonSerializerOptions ProtocolJson = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
	private readonly ConcurrentDictionary<string, CancellationTokenSource> Running = new();
	private readonly Lock PatchLock = new();
	public string Name => "dsh-acp";
	public bool Ready {
		get {
			string? executable = settings.Engine.DshExecutable;
			if (string.IsNullOrWhiteSpace(executable)) {
				return false;
			}
			if (Path.IsPathRooted(executable) || executable.Contains(Path.DirectorySeparatorChar) || executable.Contains(Path.AltDirectorySeparatorChar)) {
				return File.Exists(executable);
			}
			string file = OperatingSystem.IsWindows() && !Path.HasExtension(executable) ? executable + ".exe" : executable;
			return (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries).Any(directory => File.Exists(Path.Combine(directory, file)));
		}
	}
	public int ActiveScopeCount => Running.Count;

	public Task RotateScopeAsync(string scope, CancellationToken token) {
		using SqlSession session = db.Open();
		session.Execute("DELETE FROM kv_config WHERE key=$p0", "dsh-session:" + scope);
		return Task.CompletedTask;
	}

	public Task RestartAsync(CancellationToken token) {
		foreach (CancellationTokenSource source in Running.Values) {
			try {
				source.Cancel();
			}
			catch (ObjectDisposedException) {
				// Ignore turns that completed and disposed their CTS concurrently.
			}
		}
		return Task.CompletedTask;
	}

	/// <summary>生成覆盖配置的补丁文件并拉起 DSH ACP 子进程。</summary>
	private Process Start() {
		string path = Path.Combine(db.DirectoryPath, "active.patch.yml");
		string provider = string.IsNullOrWhiteSpace(settings.Engine.DshProvider) ? "deepseek-account" : settings.Engine.DshProvider;
		var patch = new StringBuilder();
		patch.AppendLine("- id: system-prompt");
		patch.AppendLine("  config:");
		patch.AppendLine("    personaPrefix: '你是御坂澪。'");
		if (settings.Engine.Model is string model) {
			patch.AppendLine("- id: acp");
			patch.AppendLine("  config:");
			patch.AppendLine("    provider: " + JsonSerializer.Serialize(provider));
			patch.AppendLine("    model: " + JsonSerializer.Serialize(model));
		}
		string[] disabled = [
			"tool-plugin-manager", "tool-working-directory", "tool-bash", "tool-pwsh", "tool-jobs",
			"tool-fs", "tool-fs-search", "agent-instructions", "tool-skill", "tool-subagent-control",
			"tool-subagent", "tool-subagent-fork", "tool-workflow", "tool-goal", "tool-web",
			"tool-executor-ptc", "plan-mode"
		];
		foreach (string id in disabled) {
			patch.AppendLine("- id: " + id);
			patch.AppendLine("  disabled: true");
		}
		string content = patch.ToString();
		lock (PatchLock) {
			if (!File.Exists(path) || File.ReadAllText(path) != content) {
				File.WriteAllText(path, content);
			}
		}
		var start = new ProcessStartInfo(settings.Engine.DshExecutable!) {
			UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
			StandardInputEncoding = new UTF8Encoding(false), StandardOutputEncoding = Encoding.UTF8, CreateNoWindow = true
		};
		foreach (string arg in settings.Engine.DshArguments.Concat(["--profile", "acp", "--patch", path])) {
			start.ArgumentList.Add(arg);
		}
		if (settings.Engine.ElectronLauncher) {
			start.Environment["ELECTRON_RUN_AS_NODE"] = "1";
		}
		Process process = Process.Start(start)!;
		process.BeginErrorReadLine();
		return process;
	}

	/// <summary>在指定隔离域内启动一轮 ACP 对话，保证同一隔离域不会并发执行。</summary>
	public async Task<TurnResult> RunTurnAsync(TurnRequest request, CancellationToken token) {
		using var cancel = CancellationTokenSource.CreateLinkedTokenSource(token);
		if (!Running.TryAdd(request.Scope, cancel)) {
			throw DomainError.Conflict("隔离域正在运行");
		}
		try {
			using Process child = Start();
			try {
				return await ExchangeAsync(child, request, cancel.Token);
			}
			finally {
				try {
					child.StandardInput.Close();
				}
				catch {
					// Ignore broken pipe when child already exited.
				}
				try {
					if (!child.HasExited) {
						using var exit_timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
						try {
							await child.WaitForExitAsync(exit_timeout.Token);
						}
						catch (OperationCanceledException) {
							if (!child.HasExited) {
								child.Kill(true);
							}
						}
					}
				}
				catch {
					// Ignore process teardown race if child exited concurrently.
				}
			}
		}
		finally {
			release(request.TraceId);
			Running.TryRemove(request.Scope, out _);
		}
	}

	/// <summary>与 DSH 子进程完成 JSON-RPC 握手、新建或恢复会话、流式收发及权限审批拦截。</summary>
	private async Task<TurnResult> ExchangeAsync(Process child, TurnRequest request, CancellationToken token) {
		using SqlSession storage = db.Open();
		string key = "dsh-session:" + request.Scope;
		string? id = storage.One("SELECT value_json FROM kv_config WHERE key=$p0", key)?.Optional("value");
		var text = new StringBuilder();
		int sequence = 0;
		var write_lock = new Lock();
		void Write(object frame) {
			lock (write_lock) {
				child.StandardInput.WriteLine(JsonSerializer.Serialize(frame, ProtocolJson));
				child.StandardInput.Flush();
			}
		}
		async Task<JsonObject> CallAsync(string method, object parameters, CancellationToken read_token) {
			int serial = ++sequence;
			Write(new { Jsonrpc = "2.0", Id = serial, Method = method, Params = parameters });
			while (await child.StandardOutput.ReadLineAsync(read_token) is string line) {
				JsonObject frame = JsonNode.Parse(line)!.AsObject();
				string? incoming = frame.Optional("method");
				if (incoming is null && (int?)frame["id"] == serial) {
					if (frame["error"] is JsonObject error) {
						throw new InvalidOperationException(error.ToJsonString());
					}
					return frame["result"]!.AsObject();
				}
				JsonNode? args = frame["params"];
				if (incoming == "session/update" && (string?)args?["sessionId"] == id && args?["update"] is JsonObject update) {
					if (update.Optional("sessionUpdate") is "tool_call" or "tool_call_update") {
						request.ObserveTool?.Invoke(update);
						continue;
					}
					if (update["content"] is not JsonObject content || content["text"] is not JsonValue chunk) {
						continue;
					}
					bool message = update.Optional("sessionUpdate") == "agent_message_chunk";
					if (message) {
						text.Append(chunk.ToString());
					}
					request.Stream?.Invoke(new(message ? "text" : "thought", chunk.ToString()));
				}
				if (incoming == "session/request_permission") {
					JsonNode? choice = null;
					if (!token.IsCancellationRequested && args is JsonObject permission && id is not null && permission.Optional("sessionId") == id) {
						string title = (string?)permission["toolCall"]?["title"] ?? incoming;
						JsonNode? tool = permission["toolCall"];
						bool external_read = settings.TerritoryRoot is not null && (string?)tool?["kind"] == "read" && tool["locations"] is JsonArray { Count: > 0 } locations && locations.All(location => (string?)location?["path"] is string path && Path.IsPathFullyQualified(path) && !new Territory(settings).Contains(path));
						JsonObject row = approvals.Request(request.TraceId, title, permission, title, request.Scope, external_read, db.Clock.GetUtcNow().AddMinutes(10));
						if (row.Required("status") == "pending") {
							request.Status?.Invoke("waiting_approval", title);
						}
						bool allowed = await approvals.WaitForResolutionAsync(row.Required("approval_id"), token);
						request.Status?.Invoke("thinking", "");
						choice = permission["options"]!.AsArray().FirstOrDefault(option => (string?)option?["kind"] == (allowed ? "allow_once" : "reject_once"))?["optionId"];
					}
					object outcome = choice is null ? new { Outcome = "cancelled" } : (object)new { Outcome = "selected", OptionId = choice };
					Write(new { Jsonrpc = "2.0", Id = frame["id"], Result = new { Outcome = outcome } });
				}
			}
			throw new EndOfStreamException("DSH ACP stdout closed during " + method);
		}
		JsonObject capabilities = await CallAsync("initialize", new { ProtocolVersion = 1, ClientCapabilities = new JsonObject() }, token);
		string cwd = Path.GetFullPath(settings.TerritoryRoot ?? Path.Combine(db.DirectoryPath, "workspace"));
		Directory.CreateDirectory(cwd);
		var parameters = new JsonObject { ["cwd"] = cwd, ["mcpServers"] = new JsonArray(bridge(request)) };
		bool fresh = id is null;
		if (!fresh) {
			try {
				JsonObject resume_parameters = parameters.DeepClone().AsObject();
				resume_parameters["sessionId"] = id;
				await CallAsync("session/resume", resume_parameters, token);
			}
			catch (OperationCanceledException) {
				throw;
			}
			catch {
				await RotateScopeAsync(request.Scope, CancellationToken.None);
				fresh = true;
				id = null;
			}
		}
		if (fresh) {
			id = (await CallAsync("session/new", parameters, token)).Required("sessionId");
			db.Write(session => {
				if (session.Count("SELECT count(*) FROM kv_config WHERE key LIKE 'dsh-session:%' AND key<>$p1 AND json_extract(value_json,'$')=$p0", id, key) != 0) {
					throw DomainError.Conflict("重复的 ACP 会话");
				}
				return session.Execute("INSERT INTO kv_config(key,value_json,updated_at) VALUES($p0,$p1,$p2) ON CONFLICT(key) DO UPDATE SET value_json=excluded.value_json,updated_at=excluded.updated_at", key, JsonSerializer.Serialize(id), db.Now);
			});
		}
		string prompt = request.BuildInput(id!, fresh).ToJsonString(TurnRequest.PromptJson);
		try {
			JsonObject result = await CallAsync("session/prompt", new { SessionId = id, Prompt = new[] { new { Type = "text", Text = prompt } } }, token);
			return new(text.ToString(), result.Required("stopReason"));
		}
		catch (OperationCanceledException) {
			try {
				Write(new { Jsonrpc = "2.0", Method = "session/cancel", Params = new { SessionId = id } });
			}
			catch {
				// Preserve cancellation instead of failing with IOException on closed stdin.
			}
			throw;
		}
		finally {
			if (id is not null && capabilities["agentCapabilities"]?["sessionCapabilities"]?["close"] is not null && !child.HasExited) {
				using var close_timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
				try {
					await CallAsync("session/close", new { SessionId = id }, close_timeout.Token);
				}
				catch {
					// Force kill below if the child fails to acknowledge session/close cleanly.
				}
				if (!child.HasExited) {
					child.Kill(true);
				}
			}
		}
	}
}
