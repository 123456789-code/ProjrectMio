using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Xml.Linq;
using Microsoft.AspNetCore.DataProtection.Repositories;
using Mio.Core;
using Mio.Core.Chat;
using Mio.Core.Domain;
using Mio.Core.Engine;
using Mio.Core.Memory;
using Mio.Core.Initiative;
using Mio.Core.Plugins;
using Mio.Core.Storage;

namespace Mio.Host;

/// <summary>ASP.NET Core DataProtection 密钥库，把 Cookie 加密密钥持久化到 SQLite。</summary>
internal sealed class KeyRepository(Database db) : IXmlRepository {
	public IReadOnlyCollection<XElement> GetAllElements() {
		using SqlSession session = db.Open();
		return session.Rows("SELECT value_json FROM kv_config WHERE key LIKE 'cookie-key:%'").Select(row => XElement.Parse(row.Required("value"))).ToArray();
	}

	public void StoreElement(XElement element, string friendly_name) {
		using SqlSession session = db.Open();
		session.Execute("INSERT INTO kv_config VALUES($p0,$p1,$p2)", "cookie-key:" + friendly_name, JsonSerializer.Serialize(element.ToString()), db.Now);
	}
}

/// <summary>本机托盘与 MCP 桥接共用的随机通信密钥（启动时生成并限制仅当前用户可读）。</summary>
public sealed class TraySecret {
	private readonly byte[] Secret = Encoding.ASCII.GetBytes(Convert.ToHexString(RandomNumberGenerator.GetBytes(32)));
	public string Text => Encoding.ASCII.GetString(Secret);

	internal bool Matches(string supplied) {
		return CryptographicOperations.FixedTimeEquals(Secret, Encoding.UTF8.GetBytes(supplied));
	}

	internal static TraySecret Create(Database db) {
		var secret = new TraySecret();
		string path = Path.Combine(db.DirectoryPath, "tray.secret");
		string temporary = Path.Combine(db.DirectoryPath, Path.GetRandomFileName());
		var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None };
		if (!OperatingSystem.IsWindows()) {
			options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
		}
		using (var empty = new FileStream(temporary, options)) { }
		try {
			if (OperatingSystem.IsWindows()) {
				// Protect the empty file before publishing any secret bytes.
				var permissions = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "icacls.exe")) {
					UseShellExecute = false,
					CreateNoWindow = true,
					RedirectStandardError = true,
					ArgumentList = { temporary, "/inheritance:r", "/grant:r", $"{Environment.UserDomainName}\\{Environment.UserName}:(F)" }
				};
				using Process process = Process.Start(permissions)!;
				string detail = process.StandardError.ReadToEnd();
				process.WaitForExit();
				if (process.ExitCode != 0) {
					throw new IOException($"无法设置托盘密钥的用户权限 ({process.ExitCode}) {detail}");
				}
			}
			File.WriteAllBytes(temporary, secret.Secret);
			File.Move(temporary, path, true);
		}
		finally {
			File.Delete(temporary);
		}
		return secret;
	}
}

/// <summary>托盘一次性免密登录票据管理器（2 分钟有效、核销即删）。</summary>
internal sealed class TrayTickets(Database db, TraySecret credential) {
	public string Issue(string secret) {
		if (!credential.Matches(secret)) {
			throw DomainError.Forbidden();
		}
		using SqlSession session = db.Open();
		string id = session.One("SELECT account_id FROM accounts WHERE role='owner' AND disabled=0 ORDER BY created_at LIMIT 1")?.Required("account_id") ?? throw DomainError.Missing();
		string ticket = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
		string key = TicketKey(ticket);
		session.Execute("DELETE FROM kv_config WHERE key LIKE 'tray-ticket:%' AND updated_at<=$p0", db.Now);
		session.Execute("INSERT INTO kv_config VALUES($p0,$p1,$p2)", key, JsonSerializer.Serialize(id), Database.Format(db.Clock.GetUtcNow().AddMinutes(2)));
		return ticket;
	}

	private static string TicketKey(string ticket) {
		return "tray-ticket:" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(ticket)));
	}

	public Account Redeem(string ticket) {
		return db.Write(session => {
			JsonObject row = session.One("DELETE FROM kv_config WHERE key=$p0 AND updated_at>$p1 RETURNING value_json", TicketKey(ticket), db.Now) ?? throw DomainError.Forbidden();
			Account? account = session.One("SELECT * FROM accounts WHERE account_id=$p0", row.Required("value"))?.Deserialize<Account>(Database.Json);
			return account is { Role: "owner", Disabled: false } ? account : throw DomainError.Forbidden();
		});
	}
}

/// <summary>记录宿主优雅退出时的返回码（如 75 表示托盘需自动拉起重启）。</summary>
internal sealed class HostControl {
	public int ExitCode { get; set; }
}

/// <summary>管理 WebSocket 中心、聊天调度器和全部通道插件随宿主一起启停。</summary>
internal sealed class ChannelLifetime(PluginHost plugins, TraySecret secret, SocketHub hub, ChatOrchestrator chat) : IHostedService {
	public async Task StartAsync(CancellationToken cancellation_token) {
		// 触发 DI 在宿主启动时生成本机 tray.secret 文件。
		_ = secret;
		hub.Start();
		chat.Start();
		await plugins.StartAsync(cancellation_token);
	}

	public async Task StopAsync(CancellationToken cancellation_token) {
		await chat.StopAsync();
		hub.Stop();
		await plugins.StopAsync();
	}
}

/// <summary>后台定时循环，每 5 秒驱动记忆整理、自主意识调度、通道状态变化广播与系统状态推送。</summary>
internal sealed class BackgroundLoops(MemoryConsolidator memory, InitiativeScheduler initiative, PluginHost plugins, SocketHub hub, Database db, IAgentEngine engine, TimeProvider clock, ILogger<BackgroundLoops> log) : BackgroundService {
	private readonly Dictionary<string, string> ChannelSnapshots = [];
	private DateTimeOffset LastSystemBroadcast = DateTimeOffset.MinValue;

	protected override Task ExecuteAsync(CancellationToken stopping_token) {
		return Task.WhenAll(LoopAsync(memory.TickAsync, stopping_token), LoopAsync(initiative.TickAsync, stopping_token), LoopAsync(MonitorStatusAsync, stopping_token));
	}

	private Task MonitorStatusAsync(CancellationToken token) {
		foreach (IChannelPlugin plugin in plugins.AllChannels) {
			bool enabled = plugins.IsEnabled(plugin.ChannelId);
			ChannelStatus current = plugin.GetStatus();
			string state = enabled ? current.State : "disabled";
			string signature = $"{enabled}|{state}|{current.Detail}|{current.LastError}";
			if (ChannelSnapshots.TryGetValue(plugin.ChannelId, out string? previous) && previous != signature) {
				hub.Publish("channel.status", plugins.Describe(plugin), user => !user.IsInRole("guest"));
			}
			ChannelSnapshots[plugin.ChannelId] = signature;
		}
		DateTimeOffset now = clock.GetUtcNow();
		if (now - LastSystemBroadcast >= TimeSpan.FromSeconds(30)) {
			LastSystemBroadcast = now;
			using Process process = Process.GetCurrentProcess();
			using SqlSession session = db.Open();
			long pending_deliveries = session.Count("SELECT count(*) FROM deliveries WHERE status='queued'");
			hub.Publish("system.status", new {
				HostUptimeSec = (long)(DateTime.UtcNow - process.StartTime.ToUniversalTime()).TotalSeconds,
				KernelReady = engine.Ready,
				PendingDeliveries = pending_deliveries
			}, user => !user.IsInRole("guest"));
		}
		return Task.CompletedTask;
	}

	private async Task LoopAsync(Func<CancellationToken, Task> tick, CancellationToken token) {
		using var timer = new PeriodicTimer(TimeSpan.FromSeconds(5), clock);
		while (await timer.WaitForNextTickAsync(token)) {
			try {
				await tick(token);
			}
			catch (Exception error) when (!token.IsCancellationRequested) {
				log.LogError(error, "后台任务 {TaskName} 执行失败", tick.Method.DeclaringType?.Name);
			}
		}
	}
}

/// <summary>向控制面板暴露的内核操作服务，负责可用性检查及安全重启。</summary>
internal sealed class EngineControlService(IAgentEngine engine, ChatOrchestrator chat, MemoryConsolidator memory, InitiativeScheduler initiative) : IEngineControl {
	public bool Ready => engine.Ready;

	private static DomainError Unavailable() {
		return new DomainError(503, "ENGINE_UNAVAILABLE", "模型内核尚未接入");
	}

	public Task<ConsolidationResult> ConsolidateAsync(bool force, CancellationToken cancellation_token) {
		return Ready ? memory.ConsolidateNowAsync(force, cancellation_token) : throw Unavailable();
	}

	public Task<InitiativeResult> TriggerAsync(CancellationToken cancellation_token) {
		return Ready ? initiative.TriggerNowAsync(cancellation_token) : throw Unavailable();
	}

	public Task RestartAsync(CancellationToken cancellation_token) {
		if (!Ready) {
			throw Unavailable();
		}
		if (chat.Stage != "idle") {
			throw DomainError.Conflict("模型正在生成");
		}
		return engine.RestartAsync(cancellation_token);
	}
}

/// <summary>按天滚动的 JSON 行日志写入器，输出到 runtime/logs/host.log 供管理台查看。</summary>
internal sealed class HostLog(MioConfiguration configuration, TimeProvider clock) : ILoggerProvider {
	private readonly Lock Sync = new();
	private bool Disposed;
	private TimeProvider Clock => clock;
	private readonly string DirectoryPath = Path.GetFullPath(Path.Combine(configuration.StateDirectory, "logs"));
	private string FilePath => Path.Combine(DirectoryPath, "host.log");

	public ILogger CreateLogger(string category_name) {
		return new Writer(this, category_name);
	}

	public void Dispose() {
		lock (Sync) {
			Disposed = true;
		}
	}

	private void Append(string line) {
		lock (Sync) {
			if (Disposed) {
				return;
			}
			Directory.CreateDirectory(DirectoryPath);
			if (File.Exists(FilePath)) {
				DateTime previous = File.GetLastWriteTimeUtc(FilePath);
				if (previous.Date != clock.GetUtcNow().UtcDateTime.Date) {
					File.Move(FilePath, Path.Combine(DirectoryPath, $"host-{previous:yyyy-MM-dd}.log"), true);
				}
			}
			File.AppendAllText(FilePath, line + Environment.NewLine);
		}
	}

	public string[] Tail(int lines) {
		lock (Sync) {
			return File.Exists(FilePath) ? File.ReadLines(FilePath).TakeLast(lines).ToArray() : [];
		}
	}

	/// <summary>HostLog 的单分类日志写入适配器。</summary>
	private sealed class Writer(HostLog log, string category) : ILogger {
		public IDisposable? BeginScope<TState>(TState state) where TState : notnull {
			return null;
		}

		public bool IsEnabled(LogLevel log_level) {
			return log_level != LogLevel.None;
		}

		public void Log<TState>(LogLevel log_level, EventId event_id, TState state, Exception? exception, Func<TState, Exception?, string> formatter) {
			log.Append(JsonSerializer.Serialize(new { Timestamp = log.Clock.GetUtcNow().UtcDateTime, Level = log_level.ToString(), Category = category, Message = formatter(state, exception), Exception = exception?.ToString() }, Database.Json));
		}
	}
}
