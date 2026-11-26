using System.Collections.Concurrent;
using System.Text.Json.Nodes;
using Mio.Core.Domain;
using Mio.Core.Storage;

namespace Mio.Core.Plugins;

/// <summary>传给通道插件的运行上下文，提供数据库访问、入站消息写入和通道配置。</summary>
public sealed class ChannelContext(Database database, JsonObject settings) {
	public Database Database { get; } = database;
	public ChatRepository Inbound { get; } = new(database);
	public JsonObject Settings { get; } = settings;
}

/// <summary>待发送到外部通道的出站消息。</summary>
public sealed class OutboundMessage {
	public required string MessageId { get; init; }
	public required string ConversationId { get; init; }
	public required string TargetAddress { get; init; }
	public required string Text { get; init; }
	public IReadOnlyList<Attachment> Attachments { get; init; } = [];
}

/// <summary>外部通道发信后的投递回执。</summary>
public sealed class DeliveryReceipt(string status, string? platform_message_id, string meaning, string? error) {
	public string Status { get; } = status;
	public string? PlatformMessageId { get; } = platform_message_id;
	public string Meaning { get; } = meaning;
	public string? Error { get; } = error;
}

/// <summary>通道插件的当前连接状态快照。</summary>
public sealed class ChannelStatus(string state, string detail, DateTimeOffset? connected_at = null, string? last_error = null) {
	public string State { get; } = state;
	public string Detail { get; } = detail;
	public DateTimeOffset? ConnectedAt { get; } = connected_at;
	public string? LastError { get; } = last_error;
}

/// <summary>外部通道插件接口（如 QQ、Telegram、Cloudflare Tunnel 等可插拔模块）。</summary>
public interface IChannelPlugin {
	string ChannelId { get; }
	string ChannelType { get; }
	string DisplayName { get; }
	string ConfigSection {
		get {
			return string.IsNullOrEmpty(ChannelType) ? ChannelId : char.ToUpperInvariant(ChannelType[0]) + ChannelType[1..];
		}
	}
	Task StartAsync(ChannelContext context, CancellationToken cancellation_token);
	Task StopAsync();
	Task<DeliveryReceipt> SendAsync(OutboundMessage message, CancellationToken cancellation_token);
	ChannelStatus GetStatus();
	Task ReconnectAsync();
}

/// <summary>提供给大模型调用的工具描述定义。</summary>
public sealed class ToolDefinition {
	public required string Name { get; init; }
	public required string Provider { get; init; }
	public required string Category { get; init; }
	public required string Description { get; init; }
	public required JsonObject InputSchema { get; init; }
	public IReadOnlyList<string> Constraints { get; init; } = [];
	public bool Enabled { get; init; } = true;
}

/// <summary>工具提供方接口，用于向模型暴露并执行一组工具。</summary>
public interface IToolProvider {
	string Name { get; }
	IReadOnlyList<ToolDefinition> GetTools();
	Task<JsonNode?> InvokeAsync(string name, JsonObject arguments, CancellationToken cancellation_token);
}

/// <summary>插件注册与管理中心，负责通道插件的启停与全部可用工具的路由分发。</summary>
public sealed class PluginHost(IEnumerable<IChannelPlugin> channels, IEnumerable<IToolProvider> providers, ChannelContext context, RuntimeConfig config) {
	private readonly Dictionary<string, IChannelPlugin> Channels = channels.ToDictionary(plugin => plugin.ChannelId);
	private readonly ConcurrentDictionary<string, bool> Enabled = new();
	private readonly SemaphoreSlim Lifecycle = new(1);
	private readonly IToolProvider[] Providers = [.. providers];

	public IEnumerable<IChannelPlugin> AllChannels => Channels.Values;
	public IEnumerable<IChannelPlugin> EnabledChannels => Channels.Values.Where(plugin => IsEnabled(plugin.ChannelId));

	public IChannelPlugin Get(string id) {
		return Channels.GetValueOrDefault(id) ?? throw DomainError.Missing();
	}

	public bool IsEnabled(string id) {
		return Enabled.GetValueOrDefault(id);
	}

	public object Describe(IChannelPlugin plugin) {
		ChannelStatus status = plugin.GetStatus();
		return new { plugin.ChannelId, plugin.ChannelType, plugin.DisplayName, Enabled = IsEnabled(plugin.ChannelId), State = IsEnabled(plugin.ChannelId) ? status.State : "disabled", status.Detail, status.ConnectedAt, status.LastError };
	}

	public IEnumerable<object> Statuses() {
		return Channels.Values.Select(Describe);
	}

	private IEnumerable<IToolProvider> AvailableProviders() {
		JsonNode settings = config.Read()["plugins"]!;
		IEnumerable<IToolProvider> extensions = Channels.Values.Where(plugin => IsEnabled(plugin.ChannelId)).OfType<IToolProvider>();
		return Providers.Where(provider => provider is not IChannelPlugin).Concat(extensions).Where(provider => (bool?)settings[provider.Name] ?? true);
	}

	public IEnumerable<ToolDefinition> Tools() {
		return AvailableProviders().SelectMany(provider => provider.GetTools());
	}

	/// <summary>按名称路由并执行当前已启用的工具。</summary>
	public Task<JsonNode?> InvokeAsync(string name, JsonObject arguments, CancellationToken cancellation_token) {
		IToolProvider provider = AvailableProviders().SingleOrDefault(candidate => candidate.GetTools().Any(tool => tool.Name == name && tool.Enabled)) ?? throw DomainError.Missing();
		return provider.InvokeAsync(name, arguments, cancellation_token);
	}

	/// <summary>动态启用或停用指定通道插件，并把开关状态持久化到 kv_config。</summary>
	public async Task SetAsync(string id, bool enabled, CancellationToken cancellation_token) {
		await ApplyStateAsync(id, enabled, persist: true, cancellation_token);
	}

	private async Task ApplyStateAsync(string id, bool enabled, bool persist, CancellationToken cancellation_token) {
		IChannelPlugin plugin = Get(id);
		await Lifecycle.WaitAsync(cancellation_token);
		try {
			if (IsEnabled(id) != enabled) {
				if (enabled) {
					await plugin.StartAsync(context, cancellation_token);
				}
				else {
					await plugin.StopAsync();
				}
				Enabled[id] = enabled;
			}
			if (persist) {
				context.Database.Write(session => session.Execute("INSERT INTO kv_config(key,value_json,updated_at) VALUES($p0,$p1,$p2) ON CONFLICT(key) DO UPDATE SET value_json=excluded.value_json,updated_at=excluded.updated_at", "channel:" + id, enabled ? "true" : "false", context.Database.Now));
			}
		}
		finally {
			Lifecycle.Release();
		}
	}

	public async Task StartAsync(CancellationToken cancellation_token) {
		Dictionary<string, bool> saved_states = [];
		using (SqlSession session = context.Database.Open()) {
			foreach (IChannelPlugin plugin in Channels.Values) {
				JsonObject? saved = session.One("SELECT value_json FROM kv_config WHERE key=$p0", "channel:" + plugin.ChannelId);
				if (saved?["value"] is JsonValue value && value.TryGetValue(out bool flag)) {
					saved_states[plugin.ChannelId] = flag;
				}
			}
		}
		foreach (IChannelPlugin plugin in Channels.Values) {
			bool enabled = saved_states.TryGetValue(plugin.ChannelId, out bool saved)
				? saved
				: (bool?)context.Settings[plugin.ConfigSection]?["Enabled"] ?? (bool?)context.Settings[plugin.ChannelId]?["Enabled"] ?? false;
			if (!enabled) {
				continue;
			}
			try {
				await ApplyStateAsync(plugin.ChannelId, true, persist: false, cancellation_token);
			}
			catch (OperationCanceledException) when (cancellation_token.IsCancellationRequested) {
				throw;
			}
			catch {
				Enabled[plugin.ChannelId] = false;
			}
		}
	}

	public async Task StopAsync() {
		await Lifecycle.WaitAsync();
		try {
			foreach (IChannelPlugin plugin in Channels.Values.Where(plugin => IsEnabled(plugin.ChannelId))) {
				try {
					await plugin.StopAsync();
				}
				catch {
					// Ensure remaining channel plugins still get stopped cleanly during host shutdown.
				}
				Enabled[plugin.ChannelId] = false;
			}
		}
		finally {
			Lifecycle.Release();
		}
	}
}
