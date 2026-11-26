using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using Mio.Core;
using Mio.Core.Chat;
using Mio.Core.Domain;
using Mio.Core.Engine;
using Mio.Core.Plugins;
using Mio.Core.Security;
using Mio.Core.Storage;

namespace Mio.Host;

/// <summary>运行控制与管理接口，涵盖状态面板、权限审批、配置热更新、插件启停、投递重试及重启。</summary>
internal static class ControlApi {
	/// <summary>挂载运行状态查询与管理员控制接口。</summary>
	public static void Map(RouteGroupBuilder admin, RouteGroupBuilder status_group) {
		status_group.MapGet("/status", Status);
		admin.MapGet("/approvals", (Database db, ApprovalService approvals, string? status, int? limit) => {
			approvals.Expire();
			using SqlSession session = db.Open();
			return new { Items = session.Rows("SELECT a.*,acc.username AS resolved_by_username FROM approvals a LEFT JOIN accounts acc ON acc.account_id=a.resolved_by_account_id WHERE ($p0 IS NULL OR a.status=$p0) ORDER BY a.created_at DESC LIMIT $p1", status, Math.Clamp(limit ?? 50, 1, 200)), ActiveAutoWindow = approvals.Active() };
		});
		admin.MapPost("/approvals/{approval_id}/resolve", (HttpContext ctx, string approval_id, JsonObject body, ApprovalService approvals, AuditService audit) => {
			string decision = body.Required("decision");
			JsonObject resolved = approvals.Resolve(ctx.AccountId(), approval_id, decision);
			audit.RecordAccount(ctx.AccountId(), ctx.Username(), ctx.Role(), "approval.resolve", "approval", approval_id, $"{(decision == "approve" ? "批准" : "拒绝")}工具审批：{resolved.Optional("tool_name")}", new JsonObject { ["decision"] = decision, ["tool_name"] = resolved.Optional("tool_name") });
			return resolved;
		});
		admin.MapGet("/approvals/auto-window", (Database db, ApprovalService approvals) => {
			using SqlSession session = db.Open();
			return new { ActiveWindow = approvals.Active(), History = session.Rows("SELECT w.*,acc.username AS created_by_username FROM auto_approval_windows w LEFT JOIN accounts acc ON acc.account_id=w.created_by_account_id ORDER BY w.starts_at DESC,w.rowid DESC") };
		});
		admin.MapPost("/approvals/auto-window", (HttpContext ctx, JsonObject body, ApprovalService approvals, AuditService audit) => {
			JsonObject created = approvals.OpenWindow(ctx.AccountId(), body.Number("duration_minutes") ?? 0, body.Required("scope"), body.Required("reason"));
			audit.RecordAccount(ctx.AccountId(), ctx.Username(), ctx.Role(), "auto_window.open", "auto_window", created.Optional("window_id"), $"开启限时自动批准窗口（{body.Required("scope")}，{body.Number("duration_minutes")} 分钟）：{body.Required("reason")}", body);
			return Results.Json(created, statusCode: 201);
		});
		admin.MapDelete("/approvals/auto-window", (HttpContext ctx, ApprovalService approvals, AuditService audit) => {
			approvals.Revoke(ctx.AccountId());
			audit.RecordAccount(ctx.AccountId(), ctx.Username(), ctx.Role(), "auto_window.revoke", "auto_window", null, "急停撤销当前限时自动批准窗口");
			return Results.NoContent();
		});
		admin.MapGet("/config", (RuntimeConfig config) => config.Read());
		admin.MapPatch("/config", (HttpContext ctx, RuntimeConfig config, AuditService audit, JsonObject patch) => {
			JsonObject updated = config.Patch(patch);
			audit.RecordAccount(ctx.AccountId(), ctx.Username(), ctx.Role(), "config.patch", "config", "runtime", "热更新运行配置参数", patch);
			return updated;
		});
		admin.MapGet("/channels", (PluginHost plugins) => new { Items = plugins.Statuses() });
		admin.MapPost("/channels/{channel_id}/toggle", async (HttpContext ctx, string channel_id, JsonObject body, PluginHost plugins, SocketHub hub, AuditService audit, CancellationToken token) => {
			bool enabled = body.Flag("enabled") ?? throw DomainError.Invalid("缺少 enabled");
			await plugins.SetAsync(channel_id, enabled, token);
			audit.RecordAccount(ctx.AccountId(), ctx.Username(), ctx.Role(), "channel.toggle", "channel", channel_id, $"{(enabled ? "启用" : "停用")}通道插件：{channel_id}", body);
			return ChannelUpdate(channel_id, plugins, hub);
		});
		admin.MapPost("/channels/{channel_id}/reconnect", async (HttpContext ctx, string channel_id, PluginHost plugins, SocketHub hub, AuditService audit) => {
			IChannelPlugin plugin = plugins.Get(channel_id);
			if (!plugins.IsEnabled(channel_id)) {
				throw DomainError.Conflict("通道已禁用");
			}
			await plugin.ReconnectAsync();
			audit.RecordAccount(ctx.AccountId(), ctx.Username(), ctx.Role(), "channel.reconnect", "channel", channel_id, $"手动重连通道插件：{channel_id}");
			return ChannelUpdate(channel_id, plugins, hub);
		});
		admin.MapGet("/deliveries", (Database db, string? status, int? limit) => {
			using SqlSession session = db.Open();
			return new { Items = session.Rows("SELECT * FROM deliveries WHERE ($p0 IS NULL OR status=$p0) ORDER BY updated_at DESC LIMIT $p1", status, Math.Clamp(limit ?? 50, 1, 200)) };
		});
		admin.MapPost("/deliveries/{delivery_id}/retry", async (HttpContext ctx, string delivery_id, Database db, PluginHost plugins, SocketHub hub, AuditService audit, CancellationToken token) => {
			JsonObject row = await RetryAsync(delivery_id, db, plugins, hub, token);
			audit.RecordAccount(ctx.AccountId(), ctx.Username(), ctx.Role(), "delivery.retry", "delivery", delivery_id, $"手动重试投递：{delivery_id} → {row.Optional("status")}");
			return row;
		});
		admin.MapPost("/control/restart-kernel", async (HttpContext ctx, IEngineControl engine, AuditService audit, CancellationToken token) => {
			await engine.RestartAsync(token);
			audit.RecordAccount(ctx.AccountId(), ctx.Username(), ctx.Role(), "control.restart_kernel", "control", "kernel", "重启模型内核会话");
			return Results.NoContent();
		});
		admin.MapPost("/control/restart-host", (HttpContext ctx, IHostApplicationLifetime lifetime, HostControl control, AuditService audit) => {
			audit.RecordAccount(ctx.AccountId(), ctx.Username(), ctx.Role(), "control.restart_host", "control", "host", $"触发宿主优雅重启（退出码 {HostContract.RESTART_EXIT_CODE}）");
			ctx.Response.OnCompleted(() => {
				control.ExitCode = HostContract.RESTART_EXIT_CODE;
				lifetime.StopApplication();
				return Task.CompletedTask;
			});
			return Results.Accepted();
		});
		admin.MapGet("/logs", (HostLog logs, string? source, int? lines) => source is null or "host" ? new { Source = "host", Lines = logs.Tail(Math.Clamp(lines ?? 200, 1, 2000)) } : throw DomainError.Missing());
	}

	private static object ChannelUpdate(string id, PluginHost plugins, SocketHub hub) {
		object data = plugins.Describe(plugins.Get(id));
		hub.Publish("channel.status", data, user => !user.IsInRole("guest"));
		return data;
	}

	/// <summary>重试失败或排队中的外部通道投递任务。</summary>
	private static async Task<JsonObject> RetryAsync(string delivery_id, Database db, PluginHost plugins, SocketHub hub, CancellationToken token) {
		using SqlSession session = db.Open();
		JsonObject row = session.One("SELECT * FROM deliveries WHERE delivery_id=$p0", delivery_id) ?? throw DomainError.Missing();
		string channel = row.Required("channel_instance_id");
		bool online = plugins.IsEnabled(channel);
		string next = online ? "uncertain" : "queued";
		row = session.One("UPDATE deliveries SET status=$p1,attempt_count=attempt_count+$p2,updated_at=$p3,next_retry_at=NULL,error_message=NULL WHERE delivery_id=$p0 AND status IN ('queued','failed') RETURNING *", delivery_id, next, online ? 1 : 0, db.Now) ?? throw DomainError.Conflict("投递状态不允许重试");
		if (online) {
			string id = row.Required("message_id");
			JsonObject message = session.One("SELECT content_text,attachments_json FROM messages WHERE message_id=$p0", id)!;
			Attachment[] files = [.. message["attachments"]!.AsArray().Select(file => session.One("SELECT * FROM attachments WHERE attachment_id=$p0", (string)file!)!.Deserialize<Attachment>(Database.Json)!)];
			var outbound = new OutboundMessage { MessageId = id, ConversationId = row.Required("conversation_id"), TargetAddress = row.Required("target_address"), Text = message.Optional("content_text") ?? "", Attachments = files };
			DeliveryReceipt receipt;
			try {
				receipt = await plugins.Get(channel).SendAsync(outbound, token);
			}
			catch (Exception error) {
				receipt = new("uncertain", null, "无法确认投递结果", error.Message);
			}
			row = session.One("UPDATE deliveries SET status=$p1,platform_message_id=$p2,meaning=$p3,error_message=$p4,updated_at=$p5 WHERE delivery_id=$p0 RETURNING *", delivery_id, receipt.Status, receipt.PlatformMessageId, receipt.Meaning, receipt.Error, db.Now)!;
		}
		hub.ConversationEvent("delivery.updated", row.Required("conversation_id"), row);
		return row;
	}

	/// <summary>汇总宿主进程、模型内核、通道插件、任务队列、今日用量与存储占用快照。</summary>
	private static object Status(HttpContext ctx, Database db, QuotaService quotas, PluginHost plugins, MioConfiguration settings, IAgentEngine engine, ChatOrchestrator chat) {
		using Process process = Process.GetCurrentProcess();
		using SqlSession session = db.Open();
		bool admin = RolePolicy.IsAdmin(ctx.Role());
		string version = typeof(Program).Assembly.GetName().Version?.ToString(3) ?? "1.0.0";
		string platform = OperatingSystem.IsWindows() ? "windows" : OperatingSystem.IsMacOS() ? "macos" : "linux";
		long uptime_sec = (long)(DateTime.UtcNow - process.StartTime.ToUniversalTime()).TotalSeconds;
		string stage = chat.Stage;
		if (!admin) {
			return new {
				Host = new { Version = version, Platform = platform, UptimeSec = uptime_sec },
				Engine = new { engine.Name, engine.Ready, Stage = stage, Since = chat.StageSince },
				Channels = plugins.Statuses()
			};
		}
		JsonObject config = RuntimeConfig.Read(session);
		string day = quotas.DayKey;
		string blob_dir = Path.Combine(db.DirectoryPath, "attachments");
		return new {
			Host = new { Version = version, Platform = platform, Pid = Environment.ProcessId, UptimeSec = uptime_sec, MemoryMib = process.WorkingSet64 / (1024 * 1024), DotnetVersion = Environment.Version.ToString(), RemoteProxyMode = settings.TrustForwardedHeaders },
			Engine = new { engine.Name, engine.Ready, ActiveScopes = engine.ActiveScopeCount, Stage = stage, Since = chat.StageSince },
			Channels = plugins.Statuses(),
			Queues = new { QueuedMessages = session.Count("SELECT count(*) FROM messages WHERE status='queued'"), PendingDeliveries = session.Count("SELECT count(*) FROM deliveries WHERE status='queued'"), PendingApprovals = session.Count("SELECT count(*) FROM approvals WHERE status='pending' AND expires_at>$p0", db.Now), PendingReminders = session.Count("SELECT count(*) FROM reminders WHERE status='pending'") },
			UsageToday = new { DayKey = day, ChatCalls = Calls("chat"), MemoryConsolidationCalls = Calls("memory_consolidation"), MemoryConsolidationCap = config["memory"]!["daily_consolidation_cap"], InitiativeCalls = Calls("initiative"), ReminderCalls = Calls("reminder"), GuestSharedUsed = session.Count("SELECT count(*) FROM usage_records WHERE day_key=$p0 AND counted_in_shared_pool=1", day), GuestSharedCap = config["quotas"]!["guest_shared_pool_daily"] },
			Storage = new { DbBytes = new FileInfo(db.FilePath).Length, AttachmentsBytes = MeasureDirectoryBytes(blob_dir), AttachmentsWarnBytes = (long)config["storage"]!["attachments_warn_mib"]! * 1024 * 1024 }
		};

		long Calls(string category) {
			return session.Count("SELECT count(*) FROM usage_records WHERE day_key=$p0 AND category=$p1", day, category);
		}
	}

	private static long MeasureDirectoryBytes(string root) {
		if (!Directory.Exists(root)) {
			return 0;
		}
		long total = 0;
		try {
			foreach (string path in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)) {
				try {
					total += new FileInfo(path).Length;
				}
				catch (IOException) { }
				catch (UnauthorizedAccessException) { }
			}
		}
		catch (IOException) { }
		catch (UnauthorizedAccessException) { }
		return total;
	}
}
