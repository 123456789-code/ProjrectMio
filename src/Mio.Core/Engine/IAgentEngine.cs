using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Mio.Core.Plugins;

namespace Mio.Core.Engine;

/// <summary>模型内核接口，统一封装不同大模型后端的对话轮次执行和会话控制。</summary>
public interface IAgentEngine {
	string Name { get; }
	bool Ready { get; }
	int ActiveScopeCount { get; }
	/// <summary>执行一次完整对话回合（包含流式输出与工具调用）。</summary>
	Task<TurnResult> RunTurnAsync(TurnRequest request, CancellationToken token);
	/// <summary>清理或轮换指定隔离域的底层模型会话，常用于事实作废后刷新上下文。</summary>
	Task RotateScopeAsync(string scope, CancellationToken token);
	/// <summary>重启模型引擎，中断并重置所有活动会话。</summary>
	Task RestartAsync(CancellationToken token);
}

/// <summary>模型单回合结束后的完整文本和停止原因。</summary>
public sealed class TurnResult(string text, string stop_reason) {
	public string Text { get; } = text;
	public string StopReason { get; } = stop_reason;
}

/// <summary>流式输出的单个片段（正文 text 或思考 thought）。</summary>
public sealed class StreamChunk(string kind, string text) {
	public string Kind { get; } = kind;
	public string Text { get; } = text;
}

/// <summary>发往模型引擎的回合请求，打包了上下文构造、流式回调和工具执行入口。</summary>
public sealed class TurnRequest {
	public static JsonSerializerOptions PromptJson { get; } = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
	public required string Scope { get; init; }
	public required string TraceId { get; init; }
	public required IReadOnlyList<ToolDefinition> Tools { get; init; }
	public required Func<string, bool, JsonObject> BuildInput { get; init; }
	public Action<StreamChunk>? Stream { get; init; }
	public required Func<string, JsonObject, CancellationToken, Task<JsonNode?>> InvokeAsync { get; init; }
	public Action<string, string>? Status { get; init; }
	public Action<JsonObject>? ObserveTool { get; init; }
	public Action<JsonNode>? RecordInput { get; init; }
}
