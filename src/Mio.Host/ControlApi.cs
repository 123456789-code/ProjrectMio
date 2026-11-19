using System.Diagnostics;
using System.Text.Json.Nodes;
using Mio.Core;
using Mio.Core.Chat;
using Mio.Core.Domain;
using Mio.Core.Engine;
using Mio.Core.Plugins;
using Mio.Core.Security;
using Mio.Core.Storage;

namespace Mio.Host;

internal static class ControlApi {
	public static void Map(RouteGroupBuilder admin, RouteGroupBuilder status_group) {
		status_group.MapGet("/status", Status);
		admin.MapGet("/approvals", (Database db, ApprovalService approvals, string? status, int? limit) => {
			approvals.Expire();
			using SqlSession session = db.Open();
			return new { Items = session.Rows("SELECT * FROM approvals WHERE ($p0 IS NULL OR status=$p0) ORDER BY created_at DESC LIMIT $p1", status, limit ?? 50), ActiveAutoWindow = approvals.Active() };
		});
		admin.MapPost("/approvals/{approval_id}/resolve", (HttpContext ctx, string approval_id, JsonObject body, ApprovalService approvals) => approvals.Resolve(ctx.AccountId(), approval_id, body.Required("decision")));
		admin.MapGet("/approvals/auto-window", (Database db, ApprovalService approvals) => {
			using SqlSession session = db.Open();
			return new { ActiveWindow = approvals.Active(), History = session.Rows("SELECT * FROM auto_approval_windows ORDER BY starts_at DESC,rowid DESC") };
		});
		admin.MapPost("/approvals/auto-window", (HttpContext ctx, JsonObject body, ApprovalService approvals) => Results.Json(approvals.OpenWindow(ctx.AccountId(), body.Number("duration_minutes") ?? 0, body.Required("scope"), body.Required("reason")), statusCode: 201));
		admin.MapDelete("/approvals/auto-window", (HttpContext ctx, ApprovalService approvals) => {
			approvals.Revoke(ctx.AccountId());
			return Results.NoContent();
		});
		admin.MapGet("/config", (RuntimeConfig config) => config.Read());
		admin.MapPatch("/config", (RuntimeConfig config, JsonObject patch) => config.Patch(patch));
		admin.MapGet("/channels", (PluginHost plugins) => new { Items = plugins.Statuses() });
		admin.MapPost("/channels/{channel_id}/toggle", async (string channel_id, JsonObject body, PluginHost plugins, SocketHub hub, CancellationToken token) => {
			await plugins.SetAsync(channel_id, body.Flag("enabled") ?? throw DomainError.Invalid("缺少 enabled"), token);
			return ChannelUpdate(channel_id, plugins, hub);
		});
		admin.MapPost("/channels/{channel_id}/reconnect", async (string channel_id, PluginHost plugins, SocketHub hub) => {
			IChannelPlugin plugin = plugins.Get(channel_id);
			if (!plugins.IsEnabled(channel_id)) {
				throw DomainError.Conflict("通道已禁用");
			}
			await plugin.ReconnectAsync();
			return ChannelUpdate(channel_id, plugins, hub);
		});
		admin.MapGet("/deliveries", (Database db, string? status, int? limit) => {
			using SqlSession session = db.Open();
			return new { Items = session.Rows("SELECT * FROM deliveries WHERE ($p0 IS NULL OR status=$p0) ORDER BY updated_at DESC LIMIT $p1", status, limit ?? 50) };
		});
		admin.MapPost("/deliveries/{delivery_id}/retry", RetryAsync);
		admin.MapPost("/control/restart-kernel", async (IEngineControl engine, CancellationToken token) => {
			await engine.RestartAsync(token);
			return Results.NoContent();
		});
		admin.MapPost("/control/restart-host", (HttpContext ctx, IHostApplicationLifetime lifetime, HostControl control) => {
			ctx.Response.OnCompleted(() => {
				control.ExitCode = 75;
				lifetime.StopApplication();
				return Task.CompletedTask;
			});
			return Results.Accepted();
		});
		admin.MapGet("/logs", (HostLog logs, string? source, int? lines) => source is null or "host" ? new { Source = "host", Lines = logs.Tail(lines ?? 200) } : throw DomainError.Missing());
	}

	private static object ChannelUpdate(string id, PluginHost plugins, SocketHub hub) {
		object data = plugins.Describe(plugins.Get(id));
		hub.Publish("channel.status", data, user => !user.IsInRole("guest"));
		return data;
	}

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
			Attachment[] files = [.. message["attachments"]!.AsArray().Select(file => new Repository<Attachment>().Get(session, (string)file!)!)];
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
		hub.ConversationEvent("delivery.updated", row.Required("conversation_id"), row, true);
		return row;
	}

	private static object Status(Database db, QuotaService quotas, PluginHost plugins, MioConfiguration settings, IAgentEngine engine, ChatOrchestrator chat) {
		using Process process = Process.GetCurrentProcess();
		using SqlSession session = db.Open();
		JsonObject config = RuntimeConfig.Read(session);
		string day = quotas.DayKey;
		string blob_dir = Path.Combine(db.DirectoryPath, "attachments");
		return new {
			Host = new { Version = "1.0.0", Platform = OperatingSystem.IsWindows() ? "windows" : "linux", Pid = Environment.ProcessId, UptimeSec = (long)(DateTime.UtcNow - process.StartTime.ToUniversalTime()).TotalSeconds, MemoryMib = process.WorkingSet64 / (1024 * 1024), DotnetVersion = Environment.Version.ToString(), RemoteProxyMode = settings.TrustForwardedHeaders },
			Engine = new { engine.Name, engine.Ready, ActiveScopes = engine.ActiveScopeCount, chat.Stage, Since = process.StartTime.ToUniversalTime() },
			Channels = plugins.Statuses(),
			Queues = new { QueuedMessages = session.Count("SELECT count(*) FROM messages WHERE status='queued'"), PendingDeliveries = session.Count("SELECT count(*) FROM deliveries WHERE status='queued'"), PendingApprovals = session.Count("SELECT count(*) FROM approvals WHERE status='pending' AND expires_at>$p0", db.Now), PendingReminders = session.Count("SELECT count(*) FROM reminders WHERE status='pending'") },
			UsageToday = new { DayKey = day, ChatCalls = Calls("chat"), MemoryConsolidationCalls = Calls("memory_consolidation"), MemoryConsolidationCap = config["memory"]!["daily_consolidation_cap"], InitiativeCalls = Calls("initiative"), ReminderCalls = Calls("reminder"), GuestSharedUsed = session.Count("SELECT count(*) FROM usage_records WHERE day_key=$p0 AND counted_in_shared_pool=1", day), GuestSharedCap = config["quotas"]!["guest_shared_pool_daily"] },
			Storage = new { DbBytes = new FileInfo(db.FilePath).Length, AttachmentsBytes = Directory.Exists(blob_dir) ? Directory.EnumerateFiles(blob_dir, "*", SearchOption.AllDirectories).Sum(path => new FileInfo(path).Length) : 0, AttachmentsWarnBytes = (long)config["storage"]!["attachments_warn_mib"]! * 1024 * 1024 }
		};

		long Calls(string category) {
			return session.Count("SELECT count(*) FROM usage_records WHERE day_key=$p0 AND category=$p1", day, category);
		}
	}
}
