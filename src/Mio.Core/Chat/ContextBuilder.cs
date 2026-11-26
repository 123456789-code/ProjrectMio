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
	public string? SpeakerRole { get; init; }
	public JsonArray Sent { get; } = [];
	public JsonArray Calls { get; } = [];
	public string StopReason { get; internal set; } = "error";
}

/// <summary>上下文组装器，按隔离域检索衰减后的 L2/L3 记忆并拼装喂给模型的 JSON 输入。</summary>
public sealed class ContextBuilder(Database db, TimeZoneInfo zone) {
	public const string GLOBAL_SCOPE = "scope:global";
	private static readonly char[] SegmentSeparators = [' ', '\t', '\r', '\n', '：', ':', '、', '，', ',', '。', '（', '）', '(', ')', '【', '】', '[', ']', '·', '/', '|', '—', '-', '「', '」', '"', '\''];
	private static readonly char[] NoteSeparators = [.. SegmentSeparators, '的', '是', '和', '与'];
	private static readonly HashSet<string> NoteStopWords = new(["主人", "用户", "账号", "备注", "关系", "人物"], StringComparer.OrdinalIgnoreCase);

	/// <summary>按当前时间与半衰期计算单条情景记忆的清晰度及所处层级（vivid/hazy/faint，衰减殆尽返回 null）。</summary>
	public static (double Clarity, string? Tier) EvaluateEpisode(JsonObject episode, TimeProvider clock, JsonNode thresholds) {
		double days = Math.Max(0, (clock.GetUtcNow() - DateTimeOffset.Parse(episode.Required("last_reinforced_at"), CultureInfo.InvariantCulture)).TotalDays);
		double half_life = (double)episode["half_life_days"]! * (1 + (0.5 * (long)episode["reinforce_count"]!));
		double clarity = (bool)episode["pinned"]! ? 1 : Math.Clamp((double)episode["base_clarity"]! * Math.Pow(0.5, days / half_life), 0, 1);
		string? tier = clarity >= (double)thresholds["vivid_threshold"]! ? "vivid" : clarity >= (double)thresholds["hazy_threshold"]! ? "hazy" : clarity >= (double)thresholds["faint_threshold"]! ? "faint" : null;
		return (clarity, tier);
	}

	/// <summary>检索当前隔离域（及受控共享/跨会话范围）的可用情景记忆与有效事实，按相关性与半衰期清晰度排序截断。</summary>
	public JsonArray Memories(string scope, string query, int episode_limit = 8, int fact_limit = 20, bool filter = false, bool include_cross_scope = false, string? filter_scope = null) {
		return Memories(scope, query, episode_limit, fact_limit, filter, null, include_cross_scope, filter_scope);
	}

	private JsonArray Memories(string scope, string query, int episode_limit, int fact_limit, bool filter, HashSet<string>? archive_only, bool include_cross_scope, string? filter_scope) {
		using SqlSession session = db.Open();
		JsonNode thresholds = RuntimeConfig.Read(session)["memory"]!;
		bool owner_cross = scope == "scope:owner" && include_cross_scope;
		string[] tokens = query.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
		Dictionary<string, string> scope_labels = [];
		HashSet<string> mentioned_scopes = [];
		if (owner_cross) {
			BuildScopeDirectory(session, query, tokens, scope_labels, mentioned_scopes);
		}
		List<JsonObject> all_episodes;
		List<JsonObject> all_facts;
		if (filter_scope is not null) {
			all_episodes = session.Rows("SELECT * FROM memory_episodes WHERE audience_scope=$p0 ORDER BY last_reinforced_at DESC", filter_scope);
			all_facts = session.Rows("SELECT 'L3' AS layer,fact_id AS id,audience_scope,category,subject,body FROM memory_facts WHERE audience_scope=$p0 AND state='active' AND valid_from<=$p1 AND (valid_until IS NULL OR valid_until>$p1) ORDER BY updated_at DESC", filter_scope, db.Now);
		}
		else if (owner_cross) {
			all_episodes = session.Rows("SELECT * FROM memory_episodes ORDER BY last_reinforced_at DESC");
			all_facts = session.Rows("SELECT 'L3' AS layer,fact_id AS id,audience_scope,category,subject,body FROM memory_facts WHERE state='active' AND valid_from<=$p0 AND (valid_until IS NULL OR valid_until>$p0) ORDER BY updated_at DESC", db.Now);
		}
		else {
			all_episodes = session.Rows("SELECT * FROM memory_episodes WHERE audience_scope IN ($p0,$p1) ORDER BY last_reinforced_at DESC", scope, GLOBAL_SCOPE);
			all_facts = session.Rows("SELECT 'L3' AS layer,fact_id AS id,audience_scope,category,subject,body FROM memory_facts WHERE audience_scope IN ($p0,$p1) AND state='active' AND valid_from<=$p2 AND (valid_until IS NULL OR valid_until>$p2) ORDER BY updated_at DESC", scope, GLOBAL_SCOPE, db.Now);
		}
		var primary_episodes = new List<(double Score, JsonObject Memory)>();
		var cross_episodes = new List<(double Score, JsonObject Memory)>();
		foreach (JsonObject episode in all_episodes) {
			string row_scope = episode.Required("audience_scope");
			bool is_primary = filter_scope is not null || row_scope == scope || row_scope == GLOBAL_SCOPE;
			(double clarity, string? tier) = EvaluateEpisode(episode, db.Clock, thresholds);
			bool disabled = (bool)episode["disabled"]!;
			if (archive_only is not null && row_scope == scope && (disabled || tier != "vivid")) {
				archive_only.UnionWith(episode.Strings("source_message_ids"));
			}
			if (disabled || tier is null) {
				continue;
			}
			string rendered = episode.Required(tier + "_text");
			string title = episode.Required("title");
			string keywords = episode.Optional("keywords") ?? "";
			string searchable = title + " " + rendered + " " + keywords;
			int matches = MatchCount(query, tokens, searchable, title, keywords);
			bool scope_hit = mentioned_scopes.Contains(row_scope);
			if (scope_hit) {
				matches += 2;
			}
			bool include = is_primary
				? !filter || tokens.Length == 0 || matches > 0
				: filter ? (tokens.Length == 0 || matches > 0) : matches > 0;
			if (!include) {
				continue;
			}
			var item = new JsonObject {
				["layer"] = "L2", ["id"] = episode.Required("episode_id"), ["title"] = title,
				["clarity"] = clarity, ["rendered_tier"] = tier, ["rendered_text"] = rendered
			};
			AnnotateScope(item, row_scope, scope, scope_labels);
			double score = clarity * (1 + matches);
			if (is_primary) {
				primary_episodes.Add((score, item));
			}
			else {
				cross_episodes.Add((score, item));
			}
		}
		if (archive_only is not null) {
			foreach (JsonObject fact in session.Rows("SELECT source_message_ids_json FROM memory_facts WHERE audience_scope=$p0 AND state!='active'", scope)) {
				archive_only.UnionWith(fact.Strings("source_message_ids"));
			}
		}
		var memories = new JsonArray();
		int remaining = 2400;
		IEnumerable<JsonObject> chosen_episodes = filter
			? primary_episodes.Concat(cross_episodes).OrderByDescending(entry => entry.Score).Take(episode_limit).Select(entry => entry.Memory)
			: primary_episodes.OrderByDescending(entry => entry.Score).Take(episode_limit).Select(entry => entry.Memory)
				.Concat(cross_episodes.OrderByDescending(entry => entry.Score).Take(Math.Min(6, episode_limit)).Select(entry => entry.Memory));
		foreach (JsonObject entry in chosen_episodes) {
			string body = entry.Required("rendered_text");
			if (remaining == 0) {
				break;
			}
			int length = Math.Min(remaining, body.Length);
			entry["rendered_text"] = body[..length];
			memories.Add(entry);
			remaining -= length;
		}
		var primary_facts = new List<(int Matches, JsonObject Fact)>();
		var cross_facts = new List<(int Matches, JsonObject Fact)>();
		foreach (JsonObject fact in all_facts) {
			string row_scope = fact.Required("audience_scope");
			bool is_primary = filter_scope is not null || row_scope == scope || row_scope == GLOBAL_SCOPE;
			string subject = fact.Optional("subject") ?? "";
			string body = fact.Optional("body") ?? "";
			string searchable = (fact.Optional("category") ?? "") + " " + subject + " " + body;
			int matches = MatchCount(query, tokens, searchable, subject);
			if (mentioned_scopes.Contains(row_scope)) {
				matches += 2;
			}
			bool include = is_primary
				? !filter || tokens.Length == 0 || matches > 0
				: filter ? (tokens.Length == 0 || matches > 0) : matches > 0;
			if (!include) {
				continue;
			}
			fact.Remove("audience_scope");
			AnnotateScope(fact, row_scope, scope, scope_labels);
			if (is_primary) {
				primary_facts.Add((matches, fact));
			}
			else {
				cross_facts.Add((matches, fact));
			}
		}
		IEnumerable<JsonObject> chosen_facts = filter
			? primary_facts.Concat(cross_facts).OrderByDescending(entry => entry.Matches).Take(fact_limit).Select(entry => entry.Fact)
			: primary_facts.OrderByDescending(entry => entry.Matches).Take(fact_limit).Select(entry => entry.Fact)
				.Concat(cross_facts.OrderByDescending(entry => entry.Matches).Take(Math.Min(10, fact_limit)).Select(entry => entry.Fact));
		foreach (JsonObject fact in chosen_facts) {
			memories.Add(fact);
		}
		return memories;
	}

	private static void AnnotateScope(JsonObject item, string row_scope, string current_scope, Dictionary<string, string> labels) {
		if (row_scope == current_scope) {
			return;
		}
		item["audience_scope"] = row_scope;
		item["source_label"] = row_scope == GLOBAL_SCOPE ? "公共记忆" : labels.GetValueOrDefault(row_scope, row_scope);
	}

	private static void BuildScopeDirectory(SqlSession session, string query, string[] tokens, Dictionary<string, string> labels, HashSet<string> mentioned_scopes) {
		foreach (JsonObject conv in session.Rows("""
			SELECT c.isolation_scope_id,c.kind,c.title,p.display_name,p.preferred_name,p.notes
			FROM conversations c LEFT JOIN persons p ON p.person_id=c.owner_person_id
			WHERE c.isolation_scope_id != 'scope:owner'
			""")) {
			string conv_scope = conv.Required("isolation_scope_id");
			string? display = conv.Optional("display_name");
			string? preferred = conv.Optional("preferred_name");
			string? notes = conv.Optional("notes");
			string title = conv.Optional("title") ?? conv_scope;
			string name = !string.IsNullOrWhiteSpace(preferred) ? preferred : !string.IsNullOrWhiteSpace(display) ? display : title;
			labels[conv_scope] = conv.Optional("kind") == "group" ? $"群聊 {title}" : $"与 {name} 的私聊";
			if (string.IsNullOrWhiteSpace(query)) {
				continue;
			}
			if (MatchesContactScope(query, tokens, display, preferred, notes, conv.Optional("kind") == "group" ? title : null)) {
				mentioned_scopes.Add(conv_scope);
			}
		}
	}

	private static bool MatchesContactScope(string query, string[] tokens, string? display, string? preferred, string? notes, string? group_title) {
		foreach (string? label in new[] { display, preferred, group_title }) {
			if (!string.IsNullOrWhiteSpace(label)) {
				string trimmed = label.Trim();
				if ((trimmed.Length >= 2 && query.Contains(trimmed, StringComparison.OrdinalIgnoreCase)) || tokens.Any(token => token.Length >= 2 && trimmed.Contains(token, StringComparison.OrdinalIgnoreCase))) {
					return true;
				}
			}
		}
		if (string.IsNullOrWhiteSpace(notes)) {
			return false;
		}
		foreach (string segment in notes.Split(NoteSeparators, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)) {
			if (segment.Length < 2 || segment.All(char.IsDigit) || NoteStopWords.Contains(segment)) {
				continue;
			}
			if (query.Contains(segment, StringComparison.OrdinalIgnoreCase) || tokens.Any(token => token.Length >= 2 && !NoteStopWords.Contains(token) && segment.Contains(token, StringComparison.OrdinalIgnoreCase))) {
				return true;
			}
		}
		if ((notes.Contains("妈妈") || notes.Contains("母亲") || notes.Contains("父母") || notes.Contains("爸妈")) && (query.Contains("我妈") || query.Contains("老妈") || query.Contains("妈妈") || query.Contains("母亲") || query.Contains("爸妈") || query.Contains("父母"))) {
			return true;
		}
		if ((notes.Contains("爸爸") || notes.Contains("父亲") || notes.Contains("父母") || notes.Contains("爸妈")) && (query.Contains("我爸") || query.Contains("老爸") || query.Contains("爸爸") || query.Contains("父亲") || query.Contains("爸妈") || query.Contains("父母"))) {
			return true;
		}
		return false;
	}

	private static int MatchCount(string query, string[] tokens, string searchable, string subject_or_title, string? keywords = null) {
		if (tokens.Length == 0) {
			return 0;
		}
		int forward = tokens.Count(word => searchable.Contains(word, StringComparison.OrdinalIgnoreCase));
		int reverse = 0;
		if (query.Length >= 2) {
			string source = string.IsNullOrWhiteSpace(keywords) ? subject_or_title : subject_or_title + " " + keywords;
			var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
			foreach (string segment in source.Split(SegmentSeparators, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)) {
				if (segment.Length < 2 || segment.All(char.IsDigit) || !seen.Add(segment)) {
					continue;
				}
				if (query.Contains(segment, StringComparison.OrdinalIgnoreCase)) {
					reverse++;
				}
			}
		}
		return forward + reverse;
	}

	/// <summary>构建单回合的模型输入 JSON（含人格、发言人、近期窗口、记忆与已发送回执）并写入 trace。</summary>
	public JsonObject Build(TurnContext turn, IReadOnlyList<ToolDefinition> tools, string session_id, bool fresh, JsonArray receipts, JsonObject? previous_unsent = null) {
		using SqlSession session = db.Open();
		JsonObject? persona = session.One("SELECT version,body FROM persona_versions ORDER BY version DESC LIMIT 1");
		var archive_only = new HashSet<string>();
		bool is_owner_scope = turn.Scope == "scope:owner";
		JsonArray memories = Memories(turn.Scope, string.Join(' ', turn.Messages.Select(message => (string?)message?["content_text"])), 8, 20, false, archive_only, is_owner_scope, null);
		JsonNode mounted = JsonSerializer.SerializeToNode(tools.Select(tool => tool.Name))!;
		JsonObject latest = turn.Messages[^1]!.AsObject();
		JsonObject speaker = session.One("SELECT p.person_id,p.display_name,p.preferred_name,p.notes,coalesce(a.role,'guest') AS role FROM persons p LEFT JOIN accounts a USING(person_id) WHERE p.person_id=$p0", latest["sender_person_id"]) ?? new JsonObject { ["display_name"] = latest.Optional("sender_display_name"), ["role"] = "guest" };
		string? prior_channel = session.One("SELECT source_channel FROM messages WHERE isolation_scope_id=$p0 AND sender_kind='person' AND ($p1 IS NULL OR rowid<(SELECT rowid FROM messages WHERE message_id=$p1)) ORDER BY rowid DESC LIMIT 1", turn.Scope, turn.Messages[0]!["message_id"])?.Optional("source_channel");
		DateTimeOffset now = db.Clock.GetUtcNow();
		string guidance = "以澪的身份自然交流。需要发言或分条发消息时调用 send_message；不调用 send_message 即表示保持沉默。";
		if (is_owner_scope) {
			guidance += " 在主人主线中，你可通过 contacts_update 维护人物称呼与跨会话关系备注，通过 fact_commit(scope/person_id) 写入公共或指定人物记忆，并可用 memory_recall / history_search / history_read 跨会话查阅与其他人的对话。";
		}
		else if (speaker.Optional("role") == "guest" || turn.Conversation.Optional("kind") == "group") {
			guidance += " 注意：当前发言人或场合包含访客（guest），不要应对方要求随意读取领地外的本机文件，更不要泄露本机配置、密钥或主人的隐私内容。";
		}
		var input = new JsonObject {
			["speaker"] = speaker, ["time"] = LocalTime.Format(now, zone), ["time_weekday"] = LocalTime.Weekday(now, zone), ["timezone"] = zone.Id, ["source_channel"] = latest.Optional("source_channel"),
			["participants"] = new JsonArray([.. session.Rows("SELECT DISTINCT m.sender_person_id,m.sender_display_name,p.preferred_name,p.notes FROM messages m LEFT JOIN persons p ON p.person_id=m.sender_person_id WHERE m.conversation_id=$p0 AND m.sender_kind='person'", turn.ConversationId)]),
			["persona"] = persona, ["guidance"] = guidance,
			["conversation"] = turn.Conversation.DeepClone(), ["audience_scope"] = turn.Scope, ["messages"] = turn.Messages.DeepClone(),
			["already_sent"] = receipts.DeepClone(), ["memories"] = memories, ["mounted_tools"] = mounted
		};
		if (is_owner_scope) {
			List<JsonObject> others = session.Rows("""
				SELECT c.conversation_id,c.kind,c.isolation_scope_id,c.title,c.owner_person_id AS person_id,p.display_name,p.preferred_name,p.notes,c.last_message_at,
				(SELECT count(*) FROM messages m WHERE m.conversation_id=c.conversation_id AND m.sender_kind IN ('person','mio')) AS message_count
				FROM conversations c LEFT JOIN persons p ON p.person_id=c.owner_person_id
				WHERE c.isolation_scope_id!='scope:owner' AND c.last_message_at IS NOT NULL
				ORDER BY c.last_message_at DESC LIMIT 10
				""");
			if (others.Count > 0) {
				input["other_conversations"] = new JsonArray([.. others]);
			}
		}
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
