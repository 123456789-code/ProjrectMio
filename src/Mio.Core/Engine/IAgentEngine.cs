using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Mio.Core.Plugins;

namespace Mio.Core.Engine;

public interface IAgentEngine {
	string Name { get; }
	bool Ready { get; }
	int ActiveScopeCount { get; }
	Task<TurnResult> RunTurnAsync(TurnRequest request, CancellationToken token);
	Task RotateScopeAsync(string scope, CancellationToken token);
	Task RestartAsync(CancellationToken token);
}

public sealed class TurnResult(string text, string stop_reason) {
	public string Text { get; } = text;
	public string StopReason { get; } = stop_reason;
}

public sealed class StreamChunk(string kind, string text) {
	public string Kind { get; } = kind;
	public string Text { get; } = text;
}

public sealed class TurnRequest {
	public static JsonSerializerOptions PromptJson { get; } = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
	public required string Scope { get; init; }
	public required string TraceId { get; init; }
	public required IReadOnlyList<ToolDefinition> Tools { get; init; }
	public required Func<string, bool, JsonObject> BuildInput { get; init; }
	public required Action<StreamChunk> Stream { get; init; }
	public required Func<string, JsonObject, CancellationToken, Task<JsonNode?>> InvokeAsync { get; init; }
	public Action<string, string>? Status { get; init; }
	public Action<JsonObject>? ObserveTool { get; init; }
	public Action<JsonNode>? RecordInput { get; init; }
}
