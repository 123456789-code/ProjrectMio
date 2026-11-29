using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Mio.Core.Chat;
using Mio.Core.Domain;
using Mio.Core.Engine;
using Mio.Core.Plugins;
using Mio.Core.Security;
using Mio.Core.Storage;

namespace Mio.Core.Initiative;

/// <summary>自主意识与提醒调度器，定期检查到期提醒并按活跃节律决定是否唤醒澪主动思考或联系主人。</summary>
public sealed class InitiativeScheduler(Database db, TimeZoneInfo zone, IAgentEngine engine, ChatOrchestrator chat, QuotaService quotas, PluginHost plugins, IRealtimeSink sink) {
	private readonly SemaphoreSlim Gate = new(1);

	/// <summary>后台心跳入口：先触发所有到期提醒，再执行一次自主节律检查。</summary>
	public async Task TickAsync(CancellationToken token) {
		await Gate.WaitAsync(token);
		try {
			if (!engine.Ready) {
				return;
			}
			using SqlSession session = db.Open();
			foreach (JsonObject row in session.Rows("SELECT reminder_id FROM reminders WHERE status='pending' AND due_at<=$p0 ORDER BY due_at,rowid", db.Now)) {
				token.ThrowIfCancellationRequested();
				JsonObject? reminder = session.One("UPDATE reminders SET status='fired',fired_at=$p1 WHERE reminder_id=$p0 AND status='pending' RETURNING *", row["reminder_id"], db.Now);
				if (reminder is not null) {
					string? target = reminder.Optional("target_conversation_id");
					if (target is null || session.Count("SELECT count(*) FROM conversations WHERE conversation_id=$p0", target) == 0) {
						quotas.TryRecord("reminder", conversation_id: target);
						Record(session, reminder.Required("purpose"), db.Now, reminder.Optional("target_person_id"), "skipped", "提醒的目标会话不可用", "target_unavailable", [], null);
						continue;
					}
					await RunAsync(session, target, reminder.Required("purpose"), "reminder", new JsonObject { ["reminder"] = reminder, ["instructions"] = "按到期提醒的主题行动，需要发送提醒时调用 send_message，或执行安排的个人唤醒。" }, token);
				}
			}
			await RhythmAsync(session, false, token);
		}
		finally {
			Gate.Release();
		}
	}

	/// <summary>手动立即唤醒一次自主思考（跳过时间窗和冷却限制）。</summary>
	public async Task<InitiativeResult> TriggerNowAsync(CancellationToken token) {
		await Gate.WaitAsync(token);
		try {
			using SqlSession session = db.Open();
			return (await RhythmAsync(session, true, token))!;
		}
		finally {
			Gate.Release();
		}
	}

	/// <summary>评估活跃时段、静音期、空闲时长和未回复冷却后，决定跳过还是启动自主思考回合。</summary>
	private async Task<InitiativeResult?> RhythmAsync(SqlSession session, bool manual, CancellationToken token) {
		JsonObject config = RuntimeConfig.Read(session)["initiative"]!.AsObject();
		DateTimeOffset now = db.Clock.GetUtcNow();
		string? next = config.Optional("next_wake_at");
		if (!manual && (!(bool)config["enabled"]! || (next is not null && Parse(next) > now))) {
			return null;
		}
		int minimum = (int)config["min_interval_minutes"]!;
		int maximum = (int)config["max_interval_minutes"]!;
		double interval = minimum + Random.Shared.NextDouble() * (maximum - minimum);
		DateTimeOffset next_wake = OffPeakWakePolicy.AlignToNextAllowed(now.AddMinutes(interval));
		session.Execute("INSERT INTO kv_config VALUES('initiative.next_wake_at',$p0,$p1) ON CONFLICT(key) DO UPDATE SET value_json=excluded.value_json,updated_at=excluded.updated_at", JsonSerializer.Serialize(Database.Format(next_wake)), db.Now);
		if (!manual && next is null) {
			return null;
		}
		string kind = manual ? "manual_trigger" : "rhythm";
		JsonObject? owner = session.One("SELECT owner_person_id FROM conversations WHERE conversation_id='conv:owner'");
		string? person = owner?.Optional("owner_person_id");
		JsonObject? reply = session.One("SELECT rowid AS position,created_at FROM messages WHERE conversation_id='conv:owner' AND sender_kind='person' AND sender_person_id=$p0 ORDER BY rowid DESC LIMIT 1", person);
		double? idle = reply is null ? null : (now - Parse(reply.Required("created_at"))).TotalMinutes;
		JsonObject outstanding = session.One("SELECT count(*) AS total,max(created_at) AS latest FROM messages WHERE conversation_id='conv:owner' AND rowid>$p0 AND sender_kind='mio' AND status='sent' AND source_channel='mio_initiative'", reply?["position"] ?? 0)!;
		TimeOnly local = TimeOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, zone).DateTime);
		TimeOnly start = TimeOnly.Parse(config.Required("active_start"), CultureInfo.InvariantCulture);
		TimeOnly end = TimeOnly.Parse(config.Required("active_end"), CultureInfo.InvariantCulture);
		string? reason = null;
		if (owner is null) {
			reason = "owner_unavailable";
		}
		else if (!manual && config.Optional("quiet_until") is string quiet && Parse(quiet) > now) {
			reason = "quiet_until";
		}
		else if (!manual && !OffPeakWakePolicy.IsAllowed(now)) {
			reason = "outside_off_peak_window";
		}
		else if (!manual && !local.IsBetween(start, end)) {
			reason = "outside_active_hours";
		}
		else if (!manual && idle < (int)config["min_idle_minutes"]!) {
			reason = "min_idle_minutes";
		}
		else if (!manual && (int)outstanding["total"]! >= (int)config["unreplied_soft_limit"]! && outstanding.Optional("latest") is string latest && now < Parse(latest).AddMinutes((int)config["unreplied_cooldown_minutes"]!)) {
			reason = "unreplied_cooldown";
		}
		if (reason is not null) {
			return Record(session, kind, db.Now, person, "skipped", reason, reason, [], null);
		}
		JsonObject details = new() {
			["instructions"] = "自由决定是否探索、研究、使用工具、安排个人唤醒，或用 send_message 主动联系主人（已配置的通道会同步）。保持安静时不调用 send_message 即可。",
			["time"] = LocalTime.Format(now, zone), ["time_weekday"] = LocalTime.Weekday(now, zone), ["idle_minutes"] = idle,
			["poi_items"] = new JsonArray([.. session.Rows("SELECT * FROM poi_items WHERE status='active' ORDER BY priority DESC")]),
			["pending_reminders"] = new JsonArray([.. session.Rows("SELECT * FROM reminders WHERE target_conversation_id='conv:owner' AND status='pending' ORDER BY due_at")]),
			["enabled_channels"] = JsonSerializer.SerializeToNode(plugins.EnabledChannels.Select(channel => channel.ChannelId))
		};
		LocalTime.LocalizeTree(details, zone);
		return await RunAsync(session, "conv:owner", kind, "mio_initiative", details, token);
	}

	private async Task<InitiativeResult> RunAsync(SqlSession session, string conversation, string kind, string source, JsonObject details, CancellationToken token) {
		string started = db.Now;
		quotas.TryRecord(source == "reminder" ? "reminder" : "initiative", conversation_id: conversation);
		TurnContext turn = await chat.RunScheduledAsync(conversation, kind, source, details, token);
		JsonObject trace = session.One("SELECT error_message,stop_reason FROM turn_traces WHERE trace_id=$p0", turn.TraceId)!;
		string? error = trace.Optional("error_message") ?? (trace.Optional("stop_reason") == "interrupted" ? "interrupted" : null);
		var deliveries = new JsonArray();
		foreach (JsonNode? receipt in turn.Sent) {
			foreach (JsonNode? delivery in receipt!["deliveries"]!.AsArray()) {
				deliveries.Add(delivery!["delivery_id"]!.DeepClone());
			}
		}
		string action = turn.Sent.Any(receipt => (string?)receipt?["conversation_id"] == "conv:owner") ? "message_owner" :
			error is not null ? "skipped" : turn.Calls.Count > 0 || turn.Sent.Count > 0 ? "explore" : "silent";
		string summary = turn.Sent.Count > 0 ? string.Join(" / ", turn.Sent.Select(receipt => (string?)receipt?["text"])) :
			error ?? (turn.Calls.Count > 0 ? string.Join(", ", turn.Calls.Select(call => call?["tool_name"] ?? call?["title"])) : "本次保持安静");
		return Record(session, kind, started, turn.Conversation.Optional("owner_person_id"), action, summary, error, deliveries, turn.TraceId);
	}

	private InitiativeResult Record(SqlSession session, string kind, string started, string? person, string action, string summary, string? reason, JsonArray deliveries, string? trace) {
		JsonObject row = session.One("INSERT INTO initiative_events(event_id,trigger_kind,triggered_at,decision_summary,action_taken,skip_reason,target_person_id,delivery_ids_json,trace_id) VALUES($p0,$p1,$p2,$p3,$p4,$p5,$p6,$p7,$p8) RETURNING *", Database.Id(), kind, started, summary, action, reason, person, deliveries, trace)!;
		sink.AdminEvent("initiative.event", row);
		return new() { EventId = row.Required("event_id"), TraceId = trace };
	}

	private static DateTimeOffset Parse(string value) {
		return DateTimeOffset.Parse(value, CultureInfo.InvariantCulture);
	}
}
