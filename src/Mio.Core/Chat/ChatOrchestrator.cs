using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using Mio.Core.Domain;
using Mio.Core.Engine;
using Mio.Core.Plugins;
using Mio.Core.Security;
using Mio.Core.Storage;

namespace Mio.Core.Chat;

/// <summary>聊天调度中心，负责按隔离域排队防抖、合并连发消息、处理插话打断并驱动模型回合执行。</summary>
public sealed class ChatOrchestrator(Database db, RuntimeConfig config, QuotaService quotas, PluginHost plugins, IAgentEngine engine, ContextBuilder builder, IRealtimeSink sink, AuditService audit) {
	/// <summary>单个隔离域的防抖队列与运行状态。</summary>
	private sealed class Lane {
		public List<JsonObject> Pending { get; } = [];
		public long First { get; set; }
		public long Last { get; set; }
		public string State { get; set; } = "idle";
		public string? ActiveConversation { get; set; }
		public CancellationTokenSource? Active { get; set; }
		public Task Worker { get; set; } = Task.CompletedTask;
		public Dictionary<string, JsonArray> Receipts { get; } = [];
	}
	/// <summary>隔离域并发互斥锁与当前引用计数。</summary>
	private sealed class ScopeTurn {
		public SemaphoreSlim Gate { get; } = new(1);
		public int Users { get; set; }
	}

	private readonly Dictionary<string, ScopeTurn> ScopeTurns = [];
	private readonly Lock Sync = new();
	private readonly Dictionary<string, Lane> Lanes = [];
	private readonly Dictionary<string, JsonObject> UnsentByConversation = [];
	private readonly CancellationTokenSource Shutdown = new();
	private string LastStage = "idle";
	public DateTimeOffset StageSince { get; private set; } = db.Clock.GetUtcNow();
	public TimeSpan ToolDrainTimeout { get; set; } = TimeSpan.FromSeconds(5);
	public string Stage {
		get {
			lock (Sync) {
				string current = !engine.Ready ? "offline" : Lanes.Values.FirstOrDefault(lane => lane.Active is not null)?.State ?? (ScopeTurns.Count > 0 ? "thinking" : "idle");
				if (current != LastStage) {
					LastStage = current;
					StageSince = db.Clock.GetUtcNow();
				}
				return current;
			}
		}
	}

	public void Start() {
		using (SqlSession session = db.Open()) {
			session.Execute("UPDATE messages SET status='failed' WHERE status='queued'");
		}
		db.ChannelInbound += Inbound;
	}

	public async Task StopAsync() {
		db.ChannelInbound -= Inbound;
		await Shutdown.CancelAsync();
		Task[] workers;
		lock (Sync) {
			workers = [.. Lanes.Values.Select(lane => lane.Worker)];
		}
		await Task.WhenAll(workers);
	}

	private void Inbound(Message message, string instance) {
		JsonObject row = JsonSerializer.SerializeToNode(message, Database.Json)!.AsObject();
		row["channel_instance_id"] = instance;
		sink.ConversationEvent("message.created", message.ConversationId, new { message.ConversationId, Message = row });
		Enqueue(row);
	}

	/// <summary>将入站消息放入对应隔离域队列；若引擎未就绪则立刻标失败并通知前端，避免永久滞留 queued。</summary>
	public void Enqueue(JsonObject message) {
		string conversation = message.Required("conversation_id");
		if (!engine.Ready || Shutdown.IsCancellationRequested) {
			string detail = Shutdown.IsCancellationRequested ? "宿主正在关闭，消息未处理" : "模型内核未就绪，消息未处理";
			if (message["message_id"] is JsonNode message_id) {
				using SqlSession session = db.Open();
				session.Execute("UPDATE messages SET status='failed' WHERE message_id=$p0 AND status='queued'", message_id);
				sink.ConversationEvent("message.updated", conversation, new { ConversationId = conversation, MessageId = message_id, Status = "failed", Deliveries = Array.Empty<object>() });
			}
			sink.ConversationEvent("mio.status", conversation, new { ConversationId = conversation, State = "offline", Detail = detail, TraceId = (string?)null });
			if (!Shutdown.IsCancellationRequested) {
				audit.RecordSystem("chat.engine_unavailable", "conversation", conversation, detail, new JsonObject { ["message_id"] = message["message_id"]?.DeepClone(), ["engine"] = engine.Name });
			}
			return;
		}
		using SqlSession lookup = db.Open();
		string scope = lookup.One("SELECT isolation_scope_id FROM conversations WHERE conversation_id=$p0", conversation)!.Required("isolation_scope_id");
		lock (Sync) {
			if (!Lanes.TryGetValue(scope, out Lane? lane)) {
				Lanes[scope] = lane = new();
			}
			lane.Last = Stopwatch.GetTimestamp();
			if (lane.Pending.Count == 0) {
				lane.First = lane.Last;
			}
			lane.Pending.Add(message);
			if (lane.ActiveConversation == conversation) {
				lane.Active?.Cancel();
			}
			if (lane.Worker.IsCompleted) {
				lane.Worker = Task.Run(() => DrainAsync(scope, lane));
			}
		}
	}

	/// <summary>隔离域消费循环，等待防抖窗口结束后批量取出同一发言人的消息并触发回合。</summary>
	private async Task DrainAsync(string scope, Lane lane) {
		while (!Shutdown.IsCancellationRequested) {
			JsonArray batch;
			string conversation;
			JsonArray receipts;
			CancellationTokenSource? active = null;
			JsonNode chat = config.Read()["chat"]!;
			TimeSpan delay;
			lock (Sync) {
				if (lane.Pending.Count == 0) {
					Lanes.Remove(scope);
					return;
				}
				double quiet = (int)chat["debounce_ms"]! - Stopwatch.GetElapsedTime(lane.Last).TotalMilliseconds;
				double maximum = (int)chat["max_debounce_ms"]! - Stopwatch.GetElapsedTime(lane.First).TotalMilliseconds;
				delay = TimeSpan.FromMilliseconds(Math.Max(0, Math.Min(quiet, maximum)));
				conversation = lane.Pending[0].Required("conversation_id");
				batch = [];
				receipts = [];
				if (delay == TimeSpan.Zero) {
					string speaker = Speaker(lane.Pending[0]);
					foreach (JsonObject item in lane.Pending.TakeWhile(item => item.Required("conversation_id") == conversation && Speaker(item) == speaker)) {
						batch.Add(item.DeepClone());
					}
					lane.Pending.RemoveRange(0, batch.Count);
					if (lane.Pending.Count > 0) {
						lane.First = Stopwatch.GetTimestamp();
					}
					lane.Receipts.Remove(conversation, out JsonArray? previous);
					receipts = previous ?? [];
					active = CancellationTokenSource.CreateLinkedTokenSource(Shutdown.Token);
					lane.State = "thinking";
					lane.Active = active;
					lane.ActiveConversation = conversation;
				}
			}
			if (active is null) {
				try {
					await Task.Delay(delay, Shutdown.Token);
				}
				catch (OperationCanceledException) {
					return;
				}
				continue;
			}
			try {
				TurnContext completed = await RunAsync(conversation, batch, receipts, active.Token);
				JsonArray sent = completed.Sent;
				lock (Sync) {
					if (completed.StopReason == "interrupted") {
						foreach (JsonNode? receipt in sent) {
							receipts.Add(receipt?.DeepClone());
						}
						lane.Receipts[conversation] = receipts;
					}
				}
			}
			catch (OperationCanceledException) when (Shutdown.IsCancellationRequested) {
				return;
			}
			catch (Exception error) {
				try {
					using SqlSession session = db.Open();
					foreach (JsonNode? item in batch.Where(item => item?["message_id"] is not null)) {
						session.Execute("UPDATE messages SET status='failed' WHERE message_id=$p0 AND status='queued'", item!["message_id"]);
						sink.ConversationEvent("message.updated", conversation, new { ConversationId = conversation, MessageId = item["message_id"], Status = "failed", Deliveries = Array.Empty<object>() });
					}
					audit.RecordSystem("chat.lane_error", "conversation", conversation, $"消息消费循环异常：{error.Message}", new JsonObject { ["scope"] = scope, ["error"] = error.Message });
				}
				catch {
					// Never allow audit/cleanup failure to kill the lane consumer loop.
				}
			}
			finally {
				lock (Sync) {
					lane.Active = null;
					lane.ActiveConversation = null;
					active.Dispose();
				}
			}
		}
	}

	private static string Speaker(JsonNode message) {
		return (string?)message["sender_person_id"] ?? message["source_channel"] + ":" + message["channel_instance_id"] + ":" + message["sender_external_id"];
	}

	/// <summary>供定时提醒或自主节律调用，直接触发一次非聊天入站的模型回合。</summary>
	public Task<TurnContext> RunScheduledAsync(string conversation_id, string kind, string source, JsonObject details, CancellationToken token) {
		JsonObject wake = new() {
			["source_channel"] = source, ["sender_display_name"] = "调度器", ["content_text"] = details.ToJsonString(TurnRequest.PromptJson)
		};
		return RunAsync(conversation_id, [wake], [], token, kind, source);
	}

	private async Task<TurnContext> RunAsync(string conversation_id, JsonArray batch, JsonArray receipts, CancellationToken token, string kind = "chat", string? source = null) {
		using SqlSession session = db.Open();
		JsonObject conversation = session.One("SELECT * FROM conversations WHERE conversation_id=$p0", conversation_id)!;
		string speaker_role = ResolveSpeakerRole(session, conversation, batch, source);
		var turn = new TurnContext(Database.Id(), conversation, batch, plugins, engine, sink) { SourceChannelOverride = source, SpeakerRole = speaker_role };
		ScopeTurn entry;
		lock (Sync) {
			if (!ScopeTurns.TryGetValue(turn.Scope, out ScopeTurn? existing)) {
				ScopeTurns[turn.Scope] = existing = new();
			}
			entry = existing;
			entry.Users++;
		}
		try {
			await entry.Gate.WaitAsync(source is null ? CancellationToken.None : token);
			try {
				return await ExecuteAsync(session, turn, receipts, kind, token);
			}
			finally {
				entry.Gate.Release();
			}
		}
		finally {
			lock (Sync) {
				if (--entry.Users == 0) {
					ScopeTurns.Remove(turn.Scope);
					entry.Gate.Dispose();
				}
			}
		}
	}

	private static string ResolveSpeakerRole(SqlSession session, JsonObject conversation, JsonArray batch, string? source) {
		if (source is not null || conversation.Optional("kind") == "owner_unified") {
			return "owner";
		}
		string? person_id = batch.LastOrDefault()?.AsObject().Optional("sender_person_id") ?? conversation.Optional("owner_person_id");
		if (person_id is null) {
			return "guest";
		}
		return session.One("SELECT role FROM accounts WHERE person_id=$p0 AND disabled=0 ORDER BY CASE role WHEN 'owner' THEN 0 WHEN 'trusted' THEN 1 WHEN 'guest' THEN 2 ELSE 3 END LIMIT 1", person_id)?.Optional("role") ?? "guest";
	}

	/// <summary>执行单个模型回合：检查额度、组装输入、挂载工具回调并记录完整的 turn_trace。</summary>
	private async Task<TurnContext> ExecuteAsync(SqlSession session, TurnContext turn, JsonArray receipts, string kind, CancellationToken token) {
		string conversation_id = turn.ConversationId;
		JsonArray batch = turn.Messages;
		ToolDefinition[] tools = [.. plugins.Tools().Where(tool => tool.Enabled && (turn.SpeakerRole != "guest" || tool.Name is not ("shell_exec" or "python_run")))];
		session.Execute("INSERT INTO turn_traces(trace_id,conversation_id,isolation_scope_id,trigger_kind,started_at,engine_name,model_input_json,injected_memories_json,mounted_tools_json) VALUES($p0,$p1,$p2,$p6,$p3,$p4,'{}','[]',$p5)", turn.TraceId, conversation_id, turn.Scope, db.Now, engine.Name, JsonSerializer.Serialize(tools.Select(tool => tool.Name)), kind);
		void Status(string state, string detail = "") {
			lock (Sync) {
				if (kind == "chat" && Lanes.TryGetValue(turn.Scope, out Lane? active_lane)) {
					active_lane.State = state;
				}
			}
			sink.ConversationEvent("mio.status", conversation_id, new { ConversationId = conversation_id, State = state, Detail = detail, turn.TraceId });
		}
		JsonObject? previous_unsent;
		lock (Sync) {
			UnsentByConversation.Remove(conversation_id, out previous_unsent);
		}
		using var turn_cts = CancellationTokenSource.CreateLinkedTokenSource(token);
		var tool_gate = new SemaphoreSlim(1);
		var calls_sync = new Lock();
		int ended = 0;
		async Task<JsonNode?> InvokeAsync(string name, JsonObject args, CancellationToken call_token) {
			if (Volatile.Read(ref ended) != 0) {
				throw new OperationCanceledException(call_token);
			}
			using var linked = CancellationTokenSource.CreateLinkedTokenSource(turn_cts.Token, call_token);
			try {
				await tool_gate.WaitAsync(linked.Token);
			}
			catch (ObjectDisposedException) {
				throw new OperationCanceledException(linked.Token);
			}
			if (Volatile.Read(ref ended) != 0) {
				try {
					tool_gate.Release();
				}
				catch (ObjectDisposedException) { }
				throw new OperationCanceledException(linked.Token);
			}
			TurnContext.Ambient.Value = turn;
			long start = Stopwatch.GetTimestamp();
			var call = new JsonObject { ["tool_name"] = name, ["arguments"] = args.DeepClone() };
			try {
				Status("tool_running", name);
				JsonNode? result = await plugins.InvokeAsync(name, args, linked.Token);
				call["result"] = SummarizeToolResult(result);
				return result;
			}
			catch (Exception error) when (error is not OperationCanceledException) {
				call["error"] = error.Message;
				return new JsonObject { ["error"] = error.Message };
			}
			finally {
				call["duration_ms"] = (long)Stopwatch.GetElapsedTime(start).TotalMilliseconds;
				JsonNode? snapshot = null;
				lock (calls_sync) {
					if (Volatile.Read(ref ended) == 0) {
						turn.Calls.Add(call);
						snapshot = turn.Calls.DeepClone();
					}
				}
				if (snapshot is not null) {
					using SqlSession update = db.Open();
					update.Execute("UPDATE turn_traces SET tool_calls_json=$p1 WHERE trace_id=$p0", turn.TraceId, snapshot);
				}
				TurnContext.Ambient.Value = null;
				try {
					tool_gate.Release();
				}
				catch (ObjectDisposedException) { }
				if (Volatile.Read(ref ended) == 0) {
					Status("thinking");
				}
			}
		}
		var acp_calls = new Dictionary<string, JsonObject>();
		string stop = "error";
		string? failure = null;
		string? unsent_text = null;
		try {
			string identity = Speaker(batch[^1]!);
			if (kind == "chat" && !quotas.TryRecord("chat", conversation_id: conversation_id, speaker_id: identity)) {
				stop = "quota_exceeded";
				return turn;
			}
			Status("thinking");
			var request = new TurnRequest {
				TraceId = turn.TraceId, Scope = turn.Scope, Tools = tools, InvokeAsync = InvokeAsync,
				Status = Status,
				ObserveTool = update => {
					lock (calls_sync) {
						string id = update.Required("toolCallId");
						if (!acp_calls.TryGetValue(id, out JsonObject? call)) {
							acp_calls[id] = call = new JsonObject { ["source"] = "acp", ["tool_call_id"] = id };
						}
						foreach ((string key, JsonNode? value) in update) {
							call[key] = value?.DeepClone();
						}
					}
				},
				BuildInput = (id, fresh) => builder.Build(turn, tools, id, fresh, receipts, previous_unsent),
				RecordInput = payload => {
					using SqlSession record_session = db.Open();
					record_session.Execute("UPDATE turn_traces SET model_input_json=json_set(model_input_json,'$.requests',json_insert(coalesce(json_extract(model_input_json,'$.requests'),'[]'),'$[#]',json($p1))) WHERE trace_id=$p0", turn.TraceId, payload);
				}
			};
			TurnResult result = await engine.RunTurnAsync(request, turn_cts.Token);
			token.ThrowIfCancellationRequested();
			stop = result.StopReason;
			if (turn.Sent.Count == 0 && !string.IsNullOrWhiteSpace(result.Text)) {
				unsent_text = result.Text;
			}
		}
		catch (OperationCanceledException) when (token.IsCancellationRequested) {
			stop = "interrupted";
		}
		catch (Exception error) {
			failure = error.Message;
		}
		finally {
			turn.StopReason = stop;
			Volatile.Write(ref ended, 1);
			await turn_cts.CancelAsync();
			bool drained = await tool_gate.WaitAsync(ToolDrainTimeout);
			if (drained) {
				tool_gate.Release();
				tool_gate.Dispose();
			}
			else {
				audit.RecordSystem("turn.tool_drain_timeout", "turn_trace", turn.TraceId, $"工具调用清理超时（>{(int)ToolDrainTimeout.TotalSeconds}s），已强制结束回合", new JsonObject { ["conversation_id"] = conversation_id, ["scope"] = turn.Scope, ["stop_reason"] = stop, ["sent_count"] = turn.Sent.Count });
			}
			JsonNode final_calls;
			lock (calls_sync) {
				foreach (JsonObject call in acp_calls.Values) {
					turn.Calls.Add(call);
				}
				final_calls = turn.Calls.DeepClone();
			}
			TurnContext.Ambient.Value = null;
			session.Execute("UPDATE turn_traces SET completed_at=$p1,tool_calls_json=$p2,output_messages_json=$p3,stop_reason=$p4,error_message=$p5 WHERE trace_id=$p0", turn.TraceId, db.Now, final_calls, JsonSerializer.Serialize(turn.Sent.Select(receipt => (string?)receipt?["text"])), stop, failure);
			if (failure is null && stop is not ("interrupted" or "quota_exceeded") && unsent_text is not null) {
				string preview = unsent_text.Length > 200 ? unsent_text[..200] + "…" : unsent_text;
				audit.RecordMio("turn.unsent_text", "turn_trace", turn.TraceId, $"回合未调用 send_message，产生未发出正文（{unsent_text.Length} 字）", new JsonObject {
					["conversation_id"] = conversation_id, ["trigger_kind"] = kind, ["stop_reason"] = stop, ["length"] = unsent_text.Length, ["text"] = unsent_text, ["preview"] = preview
				});
				sink.AdminEvent("mio.unsent", new { ConversationId = conversation_id, TraceId = turn.TraceId, TriggerKind = kind, StopReason = stop, Text = unsent_text, Preview = preview, unsent_text.Length });
				lock (Sync) {
					UnsentByConversation[conversation_id] = new JsonObject {
						["trace_id"] = turn.TraceId,
						["trigger_kind"] = kind,
						["created_at"] = db.Now,
						["length"] = unsent_text.Length,
						["preview"] = preview,
						["note"] = "上一回合你生成了正文但未调用 send_message，因此对方并没有看到这段内容。如需传达请显式调用 send_message。"
					};
				}
			}
			foreach (JsonNode? item in batch.Where(item => item?["message_id"] is not null)) {
				string status = failure is null && stop != "quota_exceeded" ? "sent" : "failed";
				session.Execute("UPDATE messages SET trace_id=$p1,status=$p2 WHERE message_id=$p0", item!["message_id"], turn.TraceId, status);
				sink.ConversationEvent("message.updated", conversation_id, new { ConversationId = conversation_id, MessageId = item["message_id"], Status = status, Deliveries = Array.Empty<object>() });
			}
			Status("idle");
		}
		return turn;
	}

	private static JsonNode? SummarizeToolResult(JsonNode? result) {
		if (result is JsonObject obj && obj.Optional("type") == "image" && obj["data"] is JsonValue data_value) {
			JsonObject copy = obj.DeepClone().AsObject();
			copy["data"] = $"[image base64 omitted, {data_value.ToString().Length} chars]";
			return copy;
		}
		return result?.DeepClone();
	}
}
