using System.Text.Json;
using System.Text.Json.Nodes;
using Mio.Core.Domain;
using Mio.Core.Engine;
using Mio.Core.Plugins;
using Mio.Core.Storage;

namespace Mio.Core.Chat;

public interface IRealtimeSink {
	void AdminEvent(string name, object data);
	void ConversationEvent(string name, string conversation_id, object data, bool include_root = false);
}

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

public sealed class ContextBuilder(Database db, TimeZoneInfo zone) {
	public JsonArray Memories(string scope, string query, int episode_limit = 8, int fact_limit = 20, bool filter = false) {
		return Memories(scope, query, episode_limit, fact_limit, filter, null);
	}

	private JsonArray Memories(string scope, string query, int episode_limit, int fact_limit, bool filter, HashSet<string>? archive_only) {
		using SqlSession session = db.Open();
		JsonNode thresholds = RuntimeConfig.Read(session)["memory"]!;
		var ranked = new List<(double Score, JsonObject Memory)>();
		foreach (JsonObject episode in session.Rows("SELECT * FROM memory_episodes WHERE audience_scope=$p0 ORDER BY last_reinforced_at DESC", scope)) {
			double days = Math.Max(0, (db.Clock.GetUtcNow() - DateTimeOffset.Parse(episode.Required("last_reinforced_at"))).TotalDays);
			double half_life = (double)episode["half_life_days"]! * (1 + 0.5 * (int)episode["reinforce_count"]!);
			double clarity = (bool)episode["pinned"]! ? 1 : Math.Clamp((double)episode["base_clarity"]! * Math.Pow(0.5, days / half_life), 0, 1);
			string? tier = clarity >= (double)thresholds["vivid_threshold"]! ? "vivid" : clarity >= (double)thresholds["hazy_threshold"]! ? "hazy" : clarity >= (double)thresholds["faint_threshold"]! ? "faint" : null;
			bool disabled = (bool)episode["disabled"]!;
			if (archive_only is not null && (disabled || tier != "vivid")) {
				archive_only.UnionWith(episode.Strings("source_message_ids"));
			}
			if (disabled || tier is null) {
				continue;
			}
			string rendered = episode.Required(tier + "_text");
			string searchable = episode["title"] + " " + rendered + " " + episode["keywords"];
			int matches = query.Split(' ', StringSplitOptions.RemoveEmptyEntries).Count(word => searchable.Contains(word, StringComparison.OrdinalIgnoreCase));
			if (!filter || query.Length == 0 || matches > 0) {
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
		foreach (JsonObject fact in session.Rows("SELECT 'L3' AS layer,fact_id AS id,category,subject,body FROM memory_facts WHERE audience_scope=$p0 AND state='active' AND valid_from<=$p1 AND (valid_until IS NULL OR valid_until>$p1) AND ($p2='' OR instr(subject||' '||body,$p2)>0) ORDER BY updated_at DESC LIMIT $p3", scope, db.Now, filter ? query : "", fact_limit)) {
			memories.Add(fact);
		}
		return memories;
	}

	public JsonObject Build(TurnContext turn, IReadOnlyList<ToolDefinition> tools, string session_id, bool fresh, JsonArray receipts) {
		using SqlSession session = db.Open();
		JsonObject? persona = session.One("SELECT version,body FROM persona_versions ORDER BY version DESC LIMIT 1");
		var archive_only = new HashSet<string>();
		JsonArray memories = Memories(turn.Scope, string.Join(' ', turn.Messages.Select(message => (string?)message?["content_text"])), 8, 20, false, archive_only);
		JsonNode mounted = JsonSerializer.SerializeToNode(tools.Select(tool => tool.Name))!;
		JsonObject latest = turn.Messages[^1]!.AsObject();
		JsonObject speaker = session.One("SELECT p.person_id,p.display_name,p.preferred_name,coalesce(a.role,'guest') AS role FROM persons p LEFT JOIN accounts a USING(person_id) WHERE p.person_id=$p0", latest["sender_person_id"]) ?? new JsonObject { ["display_name"] = latest.Optional("sender_display_name"), ["role"] = "guest" };
		string? prior_channel = session.One("SELECT source_channel FROM messages WHERE isolation_scope_id=$p0 AND sender_kind='person' AND ($p1 IS NULL OR rowid<(SELECT rowid FROM messages WHERE message_id=$p1)) ORDER BY rowid DESC LIMIT 1", turn.Scope, turn.Messages[0]!["message_id"])?.Optional("source_channel");
		DateTimeOffset now = db.Clock.GetUtcNow();
		var input = new JsonObject {
			["speaker"] = speaker, ["time"] = LocalTime.Format(now, zone), ["time_weekday"] = LocalTime.Weekday(now, zone), ["timezone"] = zone.Id, ["source_channel"] = latest.Optional("source_channel"),
			["participants"] = new JsonArray([.. session.Rows("SELECT DISTINCT sender_person_id,sender_display_name FROM messages WHERE conversation_id=$p0 AND sender_kind='person'", turn.ConversationId)]),
			["persona"] = persona, ["guidance"] = "以澪的身份自然交流。可以直接回复、分条发消息，或保持沉默。",
			["conversation"] = turn.Conversation.DeepClone(), ["audience_scope"] = turn.Scope, ["messages"] = turn.Messages.DeepClone(),
			["already_sent"] = receipts.DeepClone(), ["memories"] = memories, ["mounted_tools"] = mounted
		};
		if (fresh || (prior_channel is not null && prior_channel != latest.Optional("source_channel"))) {
			int size = (int)RuntimeConfig.Read(session)["chat"]!["recent_window_size"]!;
			List<JsonObject> recent = session.Rows("SELECT message_id,sender_display_name,sender_person_id,source_channel,content_text,created_at FROM messages WHERE isolation_scope_id=$p0 AND ($p1 IS NULL OR rowid<(SELECT rowid FROM messages WHERE message_id=$p1)) ORDER BY rowid DESC LIMIT $p2", turn.Scope, turn.Messages[0]!["message_id"], size);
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
