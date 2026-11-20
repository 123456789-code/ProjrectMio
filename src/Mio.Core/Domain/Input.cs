using System.Text.Json;
using System.Text.Json.Nodes;

namespace Mio.Core.Domain;

/// <summary>统一业务异常，携带 HTTP 状态码、错误码和给前端看的人话提示。</summary>
public sealed class DomainError(int status, string code, string message) : Exception(message) {
	public int Status { get; } = status;
	public string Code { get; } = code;

	public static DomainError Invalid(string message) {
		return new(400, "INVALID_ARGUMENT", message);
	}

	public static DomainError Missing() {
		return new(404, "NOT_FOUND", "记录不存在");
	}

	public static DomainError Forbidden() {
		return new(403, "FORBIDDEN", "没有操作权限");
	}

	public static DomainError Conflict(string message) {
		return new(409, "CONFLICT", message);
	}
}

/// <summary>JsonObject 入参校验与字段提取扩展方法，缺参或类型不对时直接抛 DomainError。</summary>
public static class Input {
	public static string Required(this JsonObject body, string key) {
		return body.Optional(key) is string value && value.Length > 0 ? value : throw DomainError.Invalid($"缺少 {key}");
	}

	public static string? Optional(this JsonObject body, string key) {
		return body[key] is null ? null : body[key]!.GetValueKind() == JsonValueKind.String ? (string?)body[key] : throw DomainError.Invalid($"{key} 必须是字符串");
	}

	public static bool? Flag(this JsonObject body, string key) {
		if (body[key] is null) {
			return null;
		}
		return body[key] is JsonValue value && value.TryGetValue(out bool flag) ? flag : throw DomainError.Invalid($"{key} 必须是布尔值");
	}

	public static int? Number(this JsonObject body, string key) {
		if (body[key] is null) {
			return null;
		}
		return body[key] is JsonValue value && value.TryGetValue(out int number) ? number : throw DomainError.Invalid($"{key} 必须是整数");
	}

	public static string[] Strings(this JsonObject body, string key) {
		if (body[key] is null) {
			return [];
		}
		if (body[key] is not JsonArray array || array.Any(item => item?.GetValueKind() != JsonValueKind.String)) {
			throw DomainError.Invalid($"{key} 必须是字符串数组");
		}
		return [.. array.Select(item => (string)item!)];
	}

	public static JsonObject SelectFields(this JsonObject row, params string[] keys) {
		var result = new JsonObject();
		foreach (string key in keys) {
			result[key] = row[key]?.DeepClone();
		}
		return result;
	}
}
