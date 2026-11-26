using System.Text.Json.Nodes;
using Mio.Core.Engine;

namespace Mio.Core.Domain;

/// <summary>隔离域与会话 ID 规范抽象，集中管理前缀构造、解析与主人域判定，避免魔法字符串与手写切片散落全库。</summary>
public static class IsolationScope {
	public const string OWNER = "scope:owner";
	public const string GLOBAL = "scope:global";
	public const string OWNER_CONVERSATION = "conv:owner";
	public const string PERSON_SCOPE_PREFIX = "scope:person:";
	public const string PERSON_CONVERSATION_PREFIX = "conv:person:";
	public const string PERSON_ALIAS_PREFIX = "person:";

	public static bool IsOwner(string? scope) {
		return string.Equals(scope, OWNER, StringComparison.Ordinal);
	}

	public static string ForPerson(string person_id) {
		return PERSON_SCOPE_PREFIX + person_id;
	}

	public static string ConversationForPerson(string person_id) {
		return PERSON_CONVERSATION_PREFIX + person_id;
	}

	public static bool TryExtractPersonId(string input, out string person_id) {
		if (input.StartsWith(PERSON_SCOPE_PREFIX, StringComparison.Ordinal)) {
			person_id = input[PERSON_SCOPE_PREFIX.Length..];
			return person_id.Length > 0;
		}
		if (input.StartsWith(PERSON_ALIAS_PREFIX, StringComparison.Ordinal)) {
			person_id = input[PERSON_ALIAS_PREFIX.Length..];
			return person_id.Length > 0;
		}
		person_id = "";
		return false;
	}
}

/// <summary>角色权限与排序策略集中定义。</summary>
public static class RolePolicy {
	public const string ROLE_RANK_SQL = "CASE role WHEN 'owner' THEN 0 WHEN 'trusted' THEN 1 WHEN 'guest' THEN 2 ELSE 3 END";
	public const string ACCOUNT_ROLE_RANK_SQL = "CASE a.role WHEN 'owner' THEN 0 WHEN 'trusted' THEN 1 WHEN 'guest' THEN 2 ELSE 3 END";

	public static bool IsAdmin(string? role) {
		return role is "root" or "owner";
	}

	public static bool IsGuest(string? role) {
		return string.Equals(role, "guest", StringComparison.Ordinal);
	}
}

/// <summary>宿主与托盘/插件共享的进程与基础设施契约常量。</summary>
public static class HostContract {
	public const int RESTART_EXIT_CODE = 75;
	public const string DEFAULT_CHANNEL_INSTANCE = "default";
	public const string HEALTH_PATH = "/healthz";
	public const string TRAY_SECRET_HEADER = "X-Mio-Tray-Secret";
	public const string MCP_SECRET_HEADER = "X-Mio-Mcp-Secret";
	public const string MCP_TURN_HEADER = "X-Mio-Turn";
}

/// <summary>工具返回值的统一多模态内容抽象，消除编排层、引擎层与 MCP 桥接层对图片 JSON 的重复嗅探。</summary>
public static class ToolResultHelper {
	public static bool IsImage(JsonNode? result, out JsonObject image) {
		if (result is JsonObject obj && obj.Optional("type") == "image" && obj["mimeType"] is not null && obj["data"] is JsonValue) {
			image = obj;
			return true;
		}
		image = null!;
		return false;
	}

	public static JsonNode? Summarize(JsonNode? result) {
		if (IsImage(result, out JsonObject image)) {
			JsonObject copy = image.DeepClone().AsObject();
			copy["data"] = $"[image base64 omitted, {image["data"]!.ToString().Length} chars]";
			return copy;
		}
		return result?.DeepClone();
	}

	public static string FormatForModelHistory(JsonNode? result) {
		return Summarize(result)?.ToJsonString(TurnRequest.PromptJson) ?? "null";
	}

	public static JsonArray ToMcpContents(JsonNode? value) {
		var contents = new JsonArray();
		if (IsImage(value, out JsonObject image)) {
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
		return contents;
	}
}
