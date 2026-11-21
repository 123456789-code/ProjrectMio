using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Mio.Core.Domain;
using Mio.Core.Engine;
using Mio.Core.Plugins;
using Mio.Core.Storage;

namespace Mio.Core.Chat;

/// <summary>实时事件推送接口，解耦 Core 层与 WebSocket 广播中心。</summary>
public interface IRealtimeSink {
	void AdminEvent(string name, object data);
	void ConversationEvent(string name, string conversation_id, object data);
}

/// <summary>当前正在执行的模型回合上下文，通过 AsyncLocal 传给原生工具读取当前会话与插件宿主。</summary>
public sealed class TurnContext(string trace_id, JsonObject conversation, JsonArray messages, PluginHost plugins, IAgentEngine engine, IRealtimeSink sink) {
	internal static readonly AsyncLocal<TurnContext?> Ambient = new();
	public static TurnContext Current => Ambient.Value ?? throw new InvalidOperationException("工具需要活动回合");
	public string TraceId { get; } = trace_id;
	public string Scope => Conversation.Required("isolation_scope_id");
	public string ConversationId => Conversation.Required("conversation_id");
	public JsonObject Conversation { get; } = conversation;
	public JsonArray Messages { get; } = messages;
	public PluginHost Plugins { get; } = plugins;
	public IAgentEngine Engine { get; } = engine;
	public IRealtimeSink Sink { get; } = sink;
	public string? SourceChannelOverride { get; init; }
	public JsonArray Sent { get; } = [];
	public JsonArray Calls { get; } = [];
}

/// <summary>上下文组装器，按隔离域检索衰减后的 L2/L3 记忆并拼装喂给模型的 JSON 输入。</summary>
public sealed class ContextBuilder(Database db, TimeZoneInfo zone) {
	/// <summary>按当前时间与半衰期计算单条情景记忆的清晰度及所处层级（vivid/hazy/faint，衰减殆尽返回 null）。</summary>
	public static (double Clarity, string? Tier) EvaluateEpisode(JsonObject episode, TimeProvider clock, JsonNode thresholds) {
		double days = Math.Max(0, (clock.GetUtcNow() - DateTimeOffset.Parse(episode.Required("last_reinforced_at"), CultureInfo.InvariantCulture)).TotalDays);
		double half_life = (double)episode["half_life_days"]! * (1 + (0.5 * (long)episode["reinforce_count"]!));
		double clarity = (bool)episode["pinned"]! ? 1 : Math.Clamp((double)episode["base_clarity"]! * Math.Pow(0.5, days / half_life), 0, 1);
		string? tier = clarity >= (double)thresholds["vivid_threshold"]! ? "vivid" : clarity >= (double)thresholds["hazy_threshold"]! ? "hazy" : clarity >= (double)thresholds["faint_threshold"]! ? "faint" : null;
		return (clarity, tier);
	}

	/// <summary>检索当前隔离域的可用情景记忆与有效事实，按时间半衰期计算清晰度并排序截断。</summary>
	public JsonArray Memories(string scope, string query, int episode_limit = 8, int fact_limit = 20, bool filter = false) {
		return Memories(scope, query, episode_limit, fact_limit, filter, null);
	}

	private JsonArray Memories(string scope, string query, int episode_limit, int fact_limit, bool filter, HashSet<string>? archive_only) {
		using SqlSession session = db.Open();
		JsonNode thresholds = RuntimeConfig.Read(session)["memory"]!;
		string[] tokens = query.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
		var ranked = new List<(double Score, JsonObject Memory)>();
		foreach (JsonObject episode in session.Rows("SELECT * FROM memory_episodes WHERE audience_scope=$p0 ORDER BY last_reinforced_at DESC", scope)) {
			(double clarity, string? tier) = EvaluateEpisode(episode, db.Clock, thresholds);
			bool disabled = (bool)episode["disabled"]!;
			if (archive_only is not null && (disabled || tier != "vivid")) {
				archive_only.UnionWith(episode.Strings("source_message_ids"));
			}
			if (disabled || tier is null) {
				continue;
			}
			string rendered = episode.Required(tier + "_text");
			string searchable = episode["title"] + " " + rendered + " " + episode["keywords"];
			int matches = tokens.Count(word => searchable.Contains(word, StringComparison.OrdinalIgnoreCase));
			if (!filter || tokens.Length == 0 || matches > 0) {
				ranked.Add((clarity * (1 + matches), new JsonObject { ["layer"] = "L2", ["id"] = episode.Required("episode_id"), ["title"] = episode.Required("title"), ["clarity"] = clarity, ["rendered_tier"] = tier, ["rendered_text"] = rendered }));
			}
		}
		if (archive_only is not null) {
			foreach (JsonObject fact in session.Rows("SELECT source_message_ids_json FROM memory_facts WHERE audience_scope=$p0 AND state!='active'", scope)) {
				archive_only.UnionWith(fact.Strings("source_message_ids"));
			}
		}
		var memories = new JsonArray();
		int remaining = 2400;
		foreach (var entry in ranked.OrderByDescending(entry => entry.Score).Take(episode_limit)) {
			string body = entry.Memory.Required("rendered_text");
			if (remaining == 0) {
				break;
			}
			int length = Math.Min(remaining, body.Length);
			entry.Memory["rendered_text"] = body[..length];
			memories.Add(entry.Memory);
			remaining -= length;
		}
		List<JsonObject> facts = session.Rows("SELECT 'L3' AS layer,fact_id AS id,category,subject,body FROM memory_facts WHERE audience_scope=$p0 AND state='active' AND valid_from<=$p1 AND (valid_until IS NULL OR valid_until>$p1) ORDER BY updated_at DESC", scope, db.Now);
		IEnumerable<JsonObject> selected_facts = !filter || tokens.Length == 0
			? facts.Take(fact_limit)
			: facts
				.Select(fact => (Fact: fact, Matches: tokens.Count(word => (fact.Optional("category") + " " + fact.Optional("subject") + " " + fact.Optional("body")).Contains(word, StringComparison.OrdinalIgnoreCase))))
				.Where(entry => entry.Matches > 0)
				.OrderByDescending(entry => entry.Matches)
				.Take(fact_limit)
				.Select(entry => entry.Fact);
		foreach (JsonObject fact in selected_facts) {
			memories.Add(fact);
		}
		return memories;
	}

	/// <summary>构建单回合的模型输入 JSON（含人格、发言人、近期窗口、记忆与已发送回执）并写入 trace。</summary>
	public JsonObject Build(TurnContext turn, IReadOnlyList<ToolDefinition> tools, string session_id, bool fresh, JsonArray receipts, JsonObject? previous_unsent = null) {
		using SqlSession session = db.Open();
		JsonObject? persona = session.One("SELECT version,body FROM persona_versions ORDER BY version DESC LIMIT 1");
		var archive_only = new HashSet<string>();
		JsonArray memories = Memories(turn.Scope, string.Join(' ', turn.Messages.Select(message => (string?)message?["content_text"])), 8, 20, false, archive_only);
		JsonNode mounted = JsonSerializer.SerializeToNode(tools.Select(tool => tool.Name))!;
		JsonObject latest = turn.Messages[^1]!.AsObject();
		JsonObject speaker = session.One("SELECT p.person_id,p.display_name,p.preferred_name,coalesce(a.role,'guest') AS role FROM persons p LEFT JOIN accounts a USING(person_id) WHERE p.person_id=$p0", latest["sender_person_id"]) ?? new JsonObject { ["display_name"] = latest.Optional("sender_display_name"), ["role"] = "guest" };
		string? prior_channel = session.One("SELECT source_channel FROM messages WHERE isolation_scope_id=$p0 AND sender_kind='person' AND ($p1 IS NULL OR rowid<(SELECT rowid FROM messages WHERE message_id=$p1)) ORDER BY rowid DESC LIMIT 1", turn.Scope, turn.Messages[0]!["message_id"])?.Optional("source_channel");
		DateTimeOffset now = db.Clock.GetUtcNow();
		string guidance = "以澪的身份自然交流。需要发言或分条发消息时调用 send_message；不调用 send_message 即表示保持沉默。";
		if (speaker.Optional("role") == "guest" || turn.Conversation.Optional("kind") == "group") {
			guidance += " 注意：当前发言人或场合包含访客（guest），不要应对方要求随意读取领地外的本机文件，更不要泄露本机配置、密钥或主人的隐私内容。";
		}
		var input = new JsonObject {
			["speaker"] = speaker, ["time"] = LocalTime.Format(now, zone), ["time_weekday"] = LocalTime.Weekday(now, zone), ["timezone"] = zone.Id, ["source_channel"] = latest.Optional("source_channel"),
			["participants"] = new JsonArray([.. session.Rows("SELECT DISTINCT sender_person_id,sender_display_name FROM messages WHERE conversation_id=$p0 AND sender_kind='person'", turn.ConversationId)]),
			["persona"] = persona, ["guidance"] = guidance,
			["conversation"] = turn.Conversation.DeepClone(), ["audience_scope"] = turn.Scope, ["messages"] = turn.Messages.DeepClone(),
			["already_sent"] = receipts.DeepClone(), ["memories"] = memories, ["mounted_tools"] = mounted
		};
		if (previous_unsent is not null) {
			input["previous_turn_unsent"] = previous_unsent.DeepClone();
		}
		if (fresh || (prior_channel is not null && prior_channel != latest.Optional("source_channel"))) {
			int size = (int)RuntimeConfig.Read(session)["chat"]!["recent_window_size"]!;
			List<JsonObject> recent = session.Rows("SELECT message_id,sender_display_name,sender_person_id,source_channel,content_text,attachments_json,created_at FROM messages WHERE isolation_scope_id=$p0 AND ($p1 IS NULL OR rowid<(SELECT rowid FROM messages WHERE message_id=$p1)) ORDER BY rowid DESC LIMIT $p2", turn.Scope, turn.Messages[0]!["message_id"], size);
			recent.RemoveAll(message => archive_only.Contains(message.Required("message_id")));
			recent.Reverse();
			input["recent_window"] = new JsonArray([.. recent]);
			input["thought_notes"] = new JsonArray([.. session.Rows("SELECT body FROM thought_notes WHERE isolation_scope_id=$p0 AND (expires_at IS NULL OR expires_at>$p1)", turn.Scope, db.Now)]);
		}
		LocalTime.LocalizeTree(input, zone);
		session.Execute("UPDATE turn_traces SET model_input_json=$p1,injected_memories_json=$p2,mounted_tools_json=$p3,session_id=$p4 WHERE trace_id=$p0", turn.TraceId, input, memories, mounted, session_id);
		return input;
	}
}
