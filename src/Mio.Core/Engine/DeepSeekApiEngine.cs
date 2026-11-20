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
		public JsonArray Messages { get; set; } = [];
	}

	/// <summary>SSE 流式响应期间拼装中的工具调用片段。</summary>
	private sealed class PendingCall {
		public string Id { get; set; } = "";
		public StringBuilder Name { get; } = new();
		public StringBuilder Arguments { get; } = new();
	}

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
		JsonArray messages = history.Messages.DeepClone().AsArray();
		JsonObject input = request.BuildInput(history.Id, messages.Count == 0);
		messages.Add(new JsonObject { ["role"] = "user", ["content"] = input.ToJsonString(TurnRequest.PromptJson) });
		string endpoint = options.DeepSeekApiBaseUrl!.TrimEnd('/');
		endpoint += endpoint.EndsWith("/v1", StringComparison.Ordinal) ? "/chat/completions" : "/v1/chat/completions";
		while (true) {
			var payload = new JsonObject { ["model"] = options.Model, ["stream"] = true, ["messages"] = messages.DeepClone() };
			if (request.Tools.Count > 0) {
				payload["tools"] = JsonSerializer.SerializeToNode(request.Tools.Select(tool => new { Type = "function", Function = new { tool.Name, tool.Description, Parameters = tool.InputSchema } }), Database.Json);
			}
			request.RecordInput?.Invoke(payload);
			using var call = new HttpRequestMessage(HttpMethod.Post, endpoint) { Content = JsonContent.Create(payload) };
			call.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Key);
			using HttpResponseMessage response = await client.SendAsync(call, HttpCompletionOption.ResponseHeadersRead, token);
			response.EnsureSuccessStatusCode();
			using var reader = new StreamReader(await response.Content.ReadAsStreamAsync(token));
			var text = new StringBuilder();
			var reasoning = new StringBuilder();
			var calls = new SortedDictionary<int, PendingCall>();
			string? stop = null;
			while (await reader.ReadLineAsync(token) is string line) {
				if (!line.StartsWith("data:", StringComparison.Ordinal)) {
					continue;
				}
				string data = line[5..].Trim();
				if (data == "[DONE]") {
					break;
				}
				if (JsonNode.Parse(data)?["choices"] is not JsonArray { Count: > 0 } choices) {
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
					int index = (int)fragment!["index"]!;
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
				history.Messages = messages;
				return new(text.ToString(), stop);
			}
			if (reasoning.Length > 0) {
				assistant["reasoning_content"] = reasoning.ToString();
			}
			assistant["tool_calls"] = JsonSerializer.SerializeToNode(calls.Values.Select(item => new { item.Id, Type = "function", Function = new { Name = item.Name.ToString(), Arguments = item.Arguments.ToString() } }), Database.Json);
			foreach (PendingCall item in calls.Values) {
				string raw_args = item.Arguments.ToString();
				JsonObject parsed_args = string.IsNullOrWhiteSpace(raw_args) ? new JsonObject() : JsonNode.Parse(raw_args)!.AsObject();
				JsonNode? result = await request.InvokeAsync(item.Name.ToString(), parsed_args, token);
				messages.Add(new JsonObject { ["role"] = "tool", ["tool_call_id"] = item.Id, ["content"] = result?.ToJsonString(TurnRequest.PromptJson) ?? "null" });
			}
		}
	}
}
