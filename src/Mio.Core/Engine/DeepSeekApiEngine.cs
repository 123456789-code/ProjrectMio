using System.Collections.Concurrent;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Mio.Core.Domain;
using Mio.Core.Storage;

namespace Mio.Core.Engine;

/// <summary>直连 DeepSeek Chat Completions API 的引擎实现，按隔离域在内存维护对话历史并支持流式工具调用。</summary>
public sealed class DeepSeekApiEngine(EngineOptions options, HttpClient client) : IAgentEngine {
	/// <summary>按隔离域缓存在内存中的对话消息历史。</summary>
	private sealed class History {
		public string Id { get; } = Database.Id();
		public SemaphoreSlim Gate { get; } = new(1);
		public JsonArray Messages { get; set; } = [];
	}

	/// <summary>SSE 流式响应期间拼装中的工具调用片段。</summary>
	private sealed class PendingCall {
		public string Id { get; set; } = "";
		public StringBuilder Name { get; } = new();
		public StringBuilder Arguments { get; } = new();
	}

	private const int MAX_TOOL_ROUNDS = 24;
	private const int MAX_HISTORY_MESSAGES = 48;
	private const int MAX_HISTORY_CHARS = 120_000;
	private static readonly TimeSpan StreamIdleTimeout = TimeSpan.FromSeconds(90);
	private readonly ConcurrentDictionary<string, History> Histories = new();
	public string Name => "deepseek-api";
	private string? Key => string.IsNullOrEmpty(options.DeepSeekApiKeyEnv) ? null : Environment.GetEnvironmentVariable(options.DeepSeekApiKeyEnv);
	public bool Ready => !string.IsNullOrWhiteSpace(Key) && !string.IsNullOrWhiteSpace(options.Model) && Uri.TryCreate(options.DeepSeekApiBaseUrl, UriKind.Absolute, out _);
	public int ActiveScopeCount => Histories.Count;

	public Task RotateScopeAsync(string scope, CancellationToken token) {
		Histories.TryRemove(scope, out _);
		return Task.CompletedTask;
	}

	public Task RestartAsync(CancellationToken token) {
		Histories.Clear();
		return Task.CompletedTask;
	}

	/// <summary>通过 SSE 流式请求大模型并循环处理工具调用，直到模型给出最终回复。</summary>
	public async Task<TurnResult> RunTurnAsync(TurnRequest request, CancellationToken token) {
		History history = Histories.GetOrAdd(request.Scope, _ => new History());
		await history.Gate.WaitAsync(token);
		try {
			JsonArray messages = history.Messages.DeepClone().AsArray();
			JsonObject input = request.BuildInput(history.Id, messages.Count == 0);
			var user_message = new JsonObject { ["role"] = "user", ["content"] = input.ToJsonString(TurnRequest.PromptJson) };
			messages.Add(user_message);
			string endpoint = options.DeepSeekApiBaseUrl!.TrimEnd('/');
			endpoint += endpoint.EndsWith("/v1", StringComparison.Ordinal) ? "/chat/completions" : "/v1/chat/completions";
			try {
				for (int round = 0; ; round++) {
				if (round >= MAX_TOOL_ROUNDS) {
					throw new InvalidOperationException($"工具调用循环超过上限（{MAX_TOOL_ROUNDS} 轮）");
				}
				var payload = new JsonObject { ["model"] = options.Model, ["stream"] = true, ["messages"] = messages.DeepClone() };
				if (request.Tools.Count > 0) {
					payload["tools"] = JsonSerializer.SerializeToNode(request.Tools.Select(tool => new { Type = "function", Function = new { tool.Name, tool.Description, Parameters = tool.InputSchema } }), Database.Json);
				}
				request.RecordInput?.Invoke(payload);
				using var call = new HttpRequestMessage(HttpMethod.Post, endpoint) { Content = JsonContent.Create(payload) };
				call.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Key);
				using HttpResponseMessage response = await client.SendAsync(call, HttpCompletionOption.ResponseHeadersRead, token);
				if (!response.IsSuccessStatusCode) {
					string body = await response.Content.ReadAsStringAsync(token);
					if (body.Length > 512) {
						body = body[..512] + "…";
					}
					throw new HttpRequestException($"DeepSeek API 错误 HTTP {(int)response.StatusCode}: {body}", null, response.StatusCode);
				}
				using var reader = new StreamReader(await response.Content.ReadAsStreamAsync(token));
				var text = new StringBuilder();
				var reasoning = new StringBuilder();
				var calls = new SortedDictionary<int, PendingCall>();
				string? stop = null;
				while (await ReadLineWithTimeoutAsync(reader, token) is string line) {
					if (!line.StartsWith("data:", StringComparison.Ordinal)) {
						continue;
					}
					string data = line[5..].Trim();
					if (data == "[DONE]") {
						break;
					}
					JsonNode? parsed;
					try {
						parsed = JsonNode.Parse(data);
					}
					catch (JsonException) {
						continue;
					}
					if (parsed?["choices"] is not JsonArray { Count: > 0 } choices) {
						continue;
					}
					JsonNode choice = choices[0]!;
					JsonNode? delta = choice["delta"];
					stop = (string?)choice["finish_reason"] ?? stop;
					if ((string?)delta?["reasoning_content"] is string thought) {
						reasoning.Append(thought);
						request.Stream?.Invoke(new("thought", thought));
					}
					if ((string?)delta?["content"] is string part) {
						text.Append(part);
						request.Stream?.Invoke(new("text", part));
					}
					foreach (JsonNode? fragment in delta?["tool_calls"]?.AsArray() ?? []) {
						if (fragment?["index"] is not JsonValue idx_val || !idx_val.TryGetValue(out int index)) {
							continue;
						}
						if (!calls.TryGetValue(index, out PendingCall? pending)) {
							calls[index] = pending = new();
						}
						pending.Id = (string?)fragment["id"] ?? pending.Id;
						pending.Name.Append((string?)fragment["function"]?["name"]);
						pending.Arguments.Append((string?)fragment["function"]?["arguments"]);
					}
				}
				if (stop is null) {
					throw new EndOfStreamException("Completion ended before finish_reason");
				}
				var assistant = new JsonObject { ["role"] = "assistant", ["content"] = text.ToString() };
				messages.Add(assistant);
				if (calls.Count == 0) {
					history.Messages = TrimHistory(messages);
					return new(text.ToString(), stop);
				}
				if (reasoning.Length > 0) {
					assistant["reasoning_content"] = reasoning.ToString();
				}
				assistant["tool_calls"] = JsonSerializer.SerializeToNode(calls.Values.Select(item => new { item.Id, Type = "function", Function = new { Name = item.Name.ToString(), Arguments = item.Arguments.ToString() } }), Database.Json);
				foreach (PendingCall item in calls.Values) {
					string raw_args = item.Arguments.ToString();
					JsonNode? result;
					if (TryParseArguments(raw_args, out JsonObject parsed_args)) {
						result = await request.InvokeAsync(item.Name.ToString(), parsed_args, token);
					}
					else {
						result = new JsonObject { ["error"] = "工具参数不是合法的 JSON 对象，请检查格式后重试" };
					}
					messages.Add(new JsonObject { ["role"] = "tool", ["tool_call_id"] = item.Id, ["content"] = SanitizeToolContent(result) });
				}
			}
			}
			catch (OperationCanceledException) when (token.IsCancellationRequested) {
				JsonArray preserved = history.Messages.DeepClone().AsArray();
				preserved.Add(user_message.DeepClone());
				preserved.Add(new JsonObject { ["role"] = "assistant", ["content"] = "[本轮回复在生成中途被用户新消息打断]" });
				history.Messages = TrimHistory(preserved);
				throw;
			}
		}
		finally {
			history.Gate.Release();
		}
	}

	private static async Task<string?> ReadLineWithTimeoutAsync(StreamReader reader, CancellationToken token) {
		using var idle = CancellationTokenSource.CreateLinkedTokenSource(token);
		idle.CancelAfter(StreamIdleTimeout);
		try {
			return await reader.ReadLineAsync(idle.Token);
		}
		catch (OperationCanceledException) when (!token.IsCancellationRequested) {
			throw new TimeoutException($"DeepSeek SSE 流式读取空闲超过 {(int)StreamIdleTimeout.TotalSeconds} 秒");
		}
	}

	private static bool TryParseArguments(string raw_args, out JsonObject parsed_args) {
		if (string.IsNullOrWhiteSpace(raw_args)) {
			parsed_args = new JsonObject();
			return true;
		}
		try {
			if (JsonNode.Parse(raw_args) is JsonObject obj) {
				parsed_args = obj;
				return true;
			}
		}
		catch (JsonException) { }
		parsed_args = new JsonObject();
		return false;
	}

	private static string SanitizeToolContent(JsonNode? result) {
		if (result is JsonObject obj && obj.Optional("type") == "image" && obj["data"] is JsonValue data_value) {
			JsonObject copy = obj.DeepClone().AsObject();
			copy["data"] = $"[image base64 omitted, {data_value.ToString().Length} chars]";
			return copy.ToJsonString(TurnRequest.PromptJson);
		}
		return result?.ToJsonString(TurnRequest.PromptJson) ?? "null";
	}

	private static JsonArray TrimHistory(JsonArray messages) {
		int total_chars = messages.Sum(node => node?.ToJsonString(TurnRequest.PromptJson).Length ?? 0);
		int start = 0;
		while (start < messages.Count && (messages.Count - start > MAX_HISTORY_MESSAGES || total_chars > MAX_HISTORY_CHARS)) {
			int next_user = start + 1;
			while (next_user < messages.Count && (string?)messages[next_user]?["role"] != "user") {
				next_user++;
			}
			if (next_user >= messages.Count) {
				break;
			}
			for (int i = start; i < next_user; i++) {
				total_chars -= messages[i]?.ToJsonString(TurnRequest.PromptJson).Length ?? 0;
			}
			start = next_user;
		}
		if (start == 0) {
			return messages;
		}
		var trimmed = new JsonArray();
		for (int i = start; i < messages.Count; i++) {
			trimmed.Add(messages[i]?.DeepClone());
		}
		return trimmed;
	}
}
