using System.Collections.Concurrent;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Mio.Core;
using Mio.Core.Domain;
using Mio.Core.Engine;

namespace Mio.Host;

/// <summary>MCP 工具桥接器：让 DSH 子进程通过标准输入输出转调宿主的本机 /internal/mcp 工具接口。</summary>
internal sealed class McpBridge(MioConfiguration settings) {
	private static readonly JsonSerializerOptions ProtocolJson = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
	private readonly byte[] Secret = Encoding.ASCII.GetBytes(Convert.ToHexString(RandomNumberGenerator.GetBytes(32)));
	private readonly ConcurrentDictionary<string, TurnRequest> Turns = new();

	private string SecretText => Encoding.ASCII.GetString(Secret);

	private bool MatchesSecret(string supplied) {
		return CryptographicOperations.FixedTimeEquals(Secret, Encoding.UTF8.GetBytes(supplied));
	}

	/// <summary>为指定回合生成传给 DSH 的 MCP 服务器启动配置。</summary>
	public JsonObject Mount(TurnRequest turn) {
		Turns[turn.TraceId] = turn;
		string executable = Environment.ProcessPath!;
		string[] args = Path.GetFileNameWithoutExtension(executable).Equals("dotnet", StringComparison.OrdinalIgnoreCase) ? [typeof(Program).Assembly.Location, "mcp-bridge"] : ["mcp-bridge"];
		var endpoint = new UriBuilder(settings.ListenUrl) { Path = "/internal/mcp" };
		if (!endpoint.Uri.IsLoopback) {
			endpoint.Host = endpoint.Uri.HostNameType == UriHostNameType.IPv6 ? "::1" : "127.0.0.1";
		}
		return JsonSerializer.SerializeToNode(new { Name = "mio", Command = executable, Args = args, Env = new[] {
			new { Name = "MIO_MCP_URL", Value = endpoint.Uri.AbsoluteUri }, new { Name = "MIO_MCP_TURN", Value = turn.TraceId }, new { Name = "MIO_MCP_SECRET", Value = SecretText }
		} }, ProtocolJson)!.AsObject();
	}

	public void Release(string trace_id) {
		Turns.TryRemove(trace_id, out _);
	}

	/// <summary>处理来自本地 mcp-bridge 子进程的 JSON-RPC 工具列表与调用请求。</summary>
	public async Task<IResult> HandleAsync(HttpContext ctx) {
		Access.RequireLocal(ctx);
		if (!MatchesSecret(ctx.Request.Headers["X-Mio-Mcp-Secret"].ToString()) || !Turns.TryGetValue(ctx.Request.Headers["X-Mio-Turn"].ToString(), out TurnRequest? turn)) {
			throw DomainError.Forbidden();
		}
		JsonObject frame = await ctx.Request.ReadFromJsonAsync<JsonObject>(ctx.RequestAborted) ?? throw DomainError.Invalid("缺少 MCP 请求");
		if (frame["id"] is null) {
			return Results.NoContent();
		}
		JsonObject reply = new() { ["jsonrpc"] = "2.0", ["id"] = frame["id"]!.DeepClone() };
		switch (frame.Optional("method")) {
		case "initialize":
			reply["result"] = new JsonObject { ["protocolVersion"] = frame["params"]?["protocolVersion"]?.DeepClone() ?? "2024-11-05", ["capabilities"] = new JsonObject { ["tools"] = new JsonObject() }, ["serverInfo"] = new JsonObject { ["name"] = "mio", ["version"] = "2" } };
			break;
		case "ping":
			reply["result"] = new JsonObject();
			break;
		case "tools/list":
			reply["result"] = new JsonObject { ["tools"] = JsonSerializer.SerializeToNode(turn.Tools.Select(tool => new { tool.Name, tool.Description, tool.InputSchema }), ProtocolJson) };
			break;
		case "tools/call":
			JsonObject parameters = frame["params"]!.AsObject();
			JsonNode? value = await turn.InvokeAsync(parameters.Required("name"), parameters["arguments"]?.AsObject() ?? [], ctx.RequestAborted);
			var contents = new JsonArray();
			if (value is JsonObject image && image.Optional("type") == "image" && image["mimeType"] is not null && image["data"] is not null) {
				contents.Add(new JsonObject { ["type"] = "image", ["mimeType"] = image["mimeType"]!.DeepClone(), ["data"] = image["data"]!.DeepClone() });
				var meta = new JsonObject();
				foreach ((string key, JsonNode? item) in image) {
					if (key is not ("type" or "mimeType" or "data") && item is not null) {
						meta[key] = item.DeepClone();
					}
				}
				if (meta.Count > 0) {
					contents.Add(new JsonObject { ["type"] = "text", ["text"] = meta.ToJsonString(TurnRequest.PromptJson) });
				}
			}
			else {
				contents.Add(new JsonObject { ["type"] = "text", ["text"] = value?.ToJsonString(TurnRequest.PromptJson) ?? "null" });
			}
			reply["result"] = new JsonObject { ["content"] = contents, ["isError"] = value is JsonObject obj && obj.ContainsKey("error") };
			break;
		default:
			reply["error"] = new JsonObject { ["code"] = -32601, ["message"] = "Method not found" };
			break;
		}
		return Results.Json(reply);
	}

	/// <summary>独立命令行子模式（Mio.Host mcp-bridge），把标准输入输出转发给本机 HTTP MCP 接口。</summary>
	public static async Task<int> RunAsync() {
		var endpoint = new Uri(Environment.GetEnvironmentVariable("MIO_MCP_URL")!);
		if (!endpoint.IsLoopback) {
			return 1;
		}
		Console.InputEncoding = Encoding.UTF8;
		Console.OutputEncoding = new UTF8Encoding(false);
		using var client = new HttpClient(new HttpClientHandler { UseProxy = false, AllowAutoRedirect = false }) { Timeout = Timeout.InfiniteTimeSpan };
		client.DefaultRequestHeaders.Add("X-Mio-Mcp-Secret", Environment.GetEnvironmentVariable("MIO_MCP_SECRET"));
		client.DefaultRequestHeaders.Add("X-Mio-Turn", Environment.GetEnvironmentVariable("MIO_MCP_TURN"));
		while (await Console.In.ReadLineAsync() is string line) {
			using var body = new StringContent(line, Encoding.UTF8, "application/json");
			using HttpResponseMessage response = await client.PostAsync(endpoint, body);
			response.EnsureSuccessStatusCode();
			string json = await response.Content.ReadAsStringAsync();
			if (json.Length > 0) {
				await Console.Out.WriteLineAsync(json);
			}
		}
		return 0;
	}
}
