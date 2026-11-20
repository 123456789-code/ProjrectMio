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
public sealed class ChatOrchestrator(Database db, RuntimeConfig config, QuotaService quotas, PluginHost plugins, IAgentEngine engine, ContextBuilder builder, IRealtimeSink sink) {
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
	private readonly CancellationTokenSource Shutdown = new();
	public string Stage {
		get {
			lock (Sync) {
				return !engine.Ready ? "offline" : Lanes.Values.FirstOrDefault(lane => lane.Active is not null)?.State ?? (ScopeTurns.Count > 0 ? "thinking" : "idle");
			}
		}
	}

	public void Start() {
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

	/// <summary>将入站消息放入对应隔离域队列；若同一会话正在回复则打断当前回合。</summary>
	public void Enqueue(JsonObject message) {
		if (!engine.Ready || Shutdown.IsCancellationRequested) {
			return;
		}
		string conversation = message.Required("conversation_id");
		using SqlSession session = db.Open();
		string scope = session.One("SELECT isolation_scope_id FROM conversations WHERE conversation_id=$p0", conversation)!.Required("isolation_scope_id");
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
					if (active.IsCancellationRequested) {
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
			catch {
				// Prevent unexpected errors outside ExecuteAsync from killing the lane consumer loop.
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
		var turn = new TurnContext(Database.Id(), conversation, batch, plugins, engine, sink) { SourceChannelOverride = source };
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

	/// <summary>执行单个模型回合：检查额度、组装输入、挂载工具回调并记录完整的 turn_trace。</summary>
	private async Task<TurnContext> ExecuteAsync(SqlSession session, TurnContext turn, JsonArray receipts, string kind, CancellationToken token) {
		string conversation_id = turn.ConversationId;
		JsonArray batch = turn.Messages;
		ToolDefinition[] tools = [.. plugins.Tools().Where(tool => tool.Enabled)];
		session.Execute("INSERT INTO turn_traces(trace_id,conversation_id,isolation_scope_id,trigger_kind,started_at,engine_name,model_input_json,injected_memories_json,mounted_tools_json) VALUES($p0,$p1,$p2,$p6,$p3,$p4,'{}','[]',$p5)", turn.TraceId, conversation_id, turn.Scope, db.Now, engine.Name, JsonSerializer.Serialize(tools.Select(tool => tool.Name)), kind);
		void Status(string state, string detail = "") {
			lock (Sync) {
				if (kind == "chat" && Lanes.TryGetValue(turn.Scope, out Lane? active_lane)) {
					active_lane.State = state;
				}
			}
			sink.ConversationEvent("mio.status", conversation_id, new { ConversationId = conversation_id, State = state, Detail = detail, turn.TraceId });
		}
		using var tool_gate = new SemaphoreSlim(1);
		async Task<JsonNode?> InvokeAsync(string name, JsonObject args, CancellationToken call_token) {
			using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, call_token);
			await tool_gate.WaitAsync(linked.Token);
			TurnContext.Ambient.Value = turn;
			long start = Stopwatch.GetTimestamp();
			var call = new JsonObject { ["tool_name"] = name, ["arguments"] = args.DeepClone() };
			try {
				Status("tool_running", name);
				JsonNode? result = await plugins.InvokeAsync(name, args, linked.Token);
				call["result"] = result?.DeepClone();
				return result;
			}
			catch (Exception error) when (error is not OperationCanceledException) {
				call["error"] = error.Message;
				return new JsonObject { ["error"] = error.Message };
			}
			finally {
				call["duration_ms"] = (long)Stopwatch.GetElapsedTime(start).TotalMilliseconds;
				turn.Calls.Add(call);
				using SqlSession update = db.Open();
				update.Execute("UPDATE turn_traces SET tool_calls_json=$p1 WHERE trace_id=$p0", turn.TraceId, turn.Calls);
				TurnContext.Ambient.Value = null;
				tool_gate.Release();
				Status("thinking");
			}
		}
		var acp_calls = new Dictionary<string, JsonObject>();
		string stop = "error";
		string? failure = null;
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
					string id = update.Required("toolCallId");
					if (!acp_calls.TryGetValue(id, out JsonObject? call)) {
						acp_calls[id] = call = new JsonObject { ["source"] = "acp", ["tool_call_id"] = id };
					}
					foreach ((string key, JsonNode? value) in update) {
						call[key] = value?.DeepClone();
					}
				},
				BuildInput = (id, fresh) => builder.Build(turn, tools, id, fresh, receipts),
				RecordInput = payload => session.Execute("UPDATE turn_traces SET model_input_json=json_set(model_input_json,'$.requests',json_insert(coalesce(json_extract(model_input_json,'$.requests'),'[]'),'$[#]',json($p1))) WHERE trace_id=$p0", turn.TraceId, payload)
			};
			TurnResult result = await engine.RunTurnAsync(request, token);
			token.ThrowIfCancellationRequested();
			stop = result.StopReason;
		}
		catch (OperationCanceledException) when (token.IsCancellationRequested) {
			stop = "interrupted";
		}
		catch (Exception error) {
			failure = error.Message;
		}
		finally {
			await tool_gate.WaitAsync();
			tool_gate.Release();
			foreach (JsonObject call in acp_calls.Values) {
				turn.Calls.Add(call);
			}
			TurnContext.Ambient.Value = null;
			session.Execute("UPDATE turn_traces SET completed_at=$p1,tool_calls_json=$p2,output_messages_json=$p3,stop_reason=$p4,error_message=$p5 WHERE trace_id=$p0", turn.TraceId, db.Now, turn.Calls, JsonSerializer.Serialize(turn.Sent.Select(receipt => (string?)receipt?["text"])), stop, failure);
			foreach (JsonNode? item in batch.Where(item => item?["message_id"] is not null)) {
				string status = failure is null && stop != "quota_exceeded" ? "sent" : "failed";
				session.Execute("UPDATE messages SET trace_id=$p1,status=$p2 WHERE message_id=$p0", item!["message_id"], turn.TraceId, status);
				sink.ConversationEvent("message.updated", conversation_id, new { ConversationId = conversation_id, MessageId = item["message_id"], Status = status, Deliveries = Array.Empty<object>() });
			}
			Status("idle");
		}
		return turn;
	}
}
