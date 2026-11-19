using System.Collections.Concurrent;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Mio.Core.Domain;
using Mio.Core.Storage;

namespace Mio.Core.Engine;

public sealed class DeepSeekApiEngine(EngineOptions options, HttpClient client) : IAgentEngine {
	private sealed class History {
		public string Id { get; } = Database.Id();
		public JsonArray Messages { get; set; } = [];
	}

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
					request.Stream(new("thought", thought));
				}
				if ((string?)delta?["content"] is string part) {
					text.Append(part);
					request.Stream(new("text", part));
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
				JsonNode? result = await request.InvokeAsync(item.Name.ToString(), JsonNode.Parse(item.Arguments.ToString())!.AsObject(), token);
				messages.Add(new JsonObject { ["role"] = "tool", ["tool_call_id"] = item.Id, ["content"] = result?.ToJsonString(TurnRequest.PromptJson) ?? "null" });
			}
		}
	}
}
