using System.Globalization;
using System.Text.Json.Nodes;

namespace Mio.Core.Domain;

/// <summary>时区本地化工具，负责把数据库里的 UTC 时间转成用户本地时间再交给前端或模型。</summary>
public static class LocalTime {
	private static readonly HashSet<string> TimeFields = new(StringComparer.Ordinal) {
		"time", "created_at", "updated_at", "connected_at", "due_at", "fired_at", "last_message_at",
		"last_touched_at", "occurred_at", "last_reinforced_at", "valid_from", "valid_until",
		"expires_at", "resolved_at", "starts_at", "started_at", "completed_at", "triggered_at", "since"
	};

	public static string Format(DateTimeOffset instant, TimeZoneInfo zone) {
		return TimeZoneInfo.ConvertTime(instant, zone).ToString("yyyy-MM-dd'T'HH:mm:sszzz", CultureInfo.InvariantCulture);
	}

	public static string Format(string iso, TimeZoneInfo zone) {
		return DateTimeOffset.TryParse(iso, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out DateTimeOffset parsed)
			? Format(parsed, zone)
			: iso;
	}

	public static string Weekday(DateTimeOffset instant, TimeZoneInfo zone) {
		return TimeZoneInfo.ConvertTime(instant, zone).DayOfWeek switch {
			DayOfWeek.Monday => "星期一",
			DayOfWeek.Tuesday => "星期二",
			DayOfWeek.Wednesday => "星期三",
			DayOfWeek.Thursday => "星期四",
			DayOfWeek.Friday => "星期五",
			DayOfWeek.Saturday => "星期六",
			_ => "星期日"
		};
	}

	public static string NowSummary(DateTimeOffset instant, TimeZoneInfo zone) {
		return $"{Format(instant, zone)} ({Weekday(instant, zone)})";
	}

	/// <summary>递归遍历 JSON 树，把常见时间字段的值统一格式化成目标时区。</summary>
	public static JsonNode? LocalizeTree(JsonNode? node, TimeZoneInfo zone) {
		if (node is null) {
			return null;
		}
		if (node is JsonObject obj) {
			foreach (string key in obj.Select(pair => pair.Key).ToArray()) {
				JsonNode? child = obj[key];
				if (child is JsonValue value && TimeFields.Contains(key) && value.TryGetValue(out string? text) && !string.IsNullOrWhiteSpace(text)) {
					string formatted = Format(text, zone);
					if (!ReferenceEquals(formatted, text)) {
						obj[key] = formatted;
					}
				}
				else if (child is JsonObject or JsonArray) {
					LocalizeTree(child, zone);
				}
			}
		}
		else if (node is JsonArray array) {
			foreach (JsonNode? item in array) {
				LocalizeTree(item, zone);
			}
		}
		return node;
	}
}
