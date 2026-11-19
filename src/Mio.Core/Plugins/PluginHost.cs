using System.Collections.Concurrent;
using System.Text.Json.Nodes;
using Mio.Core.Domain;
using Mio.Core.Storage;

namespace Mio.Core.Plugins;

public sealed class ChannelContext(Database database, JsonObject settings) {
	public Database Database { get; } = database;
	public ChatRepository Inbound { get; } = new(database);
	public JsonObject Settings { get; } = settings;
}

public sealed class OutboundMessage {
	public required string MessageId { get; init; }
	public required string ConversationId { get; init; }
	public required string TargetAddress { get; init; }
	public required string Text { get; init; }
	public IReadOnlyList<Attachment> Attachments { get; init; } = [];
}

public sealed class DeliveryReceipt(string status, string? platform_message_id, string meaning, string? error) {
	public string Status { get; } = status;
	public string? PlatformMessageId { get; } = platform_message_id;
	public string Meaning { get; } = meaning;
	public string? Error { get; } = error;
}

public sealed class ChannelStatus(string state, string detail, DateTimeOffset? connected_at = null, string? last_error = null) {
	public string State { get; } = state;
	public string Detail { get; } = detail;
	public DateTimeOffset? ConnectedAt { get; } = connected_at;
	public string? LastError { get; } = last_error;
}

public interface IChannelPlugin {
	string ChannelId { get; }
	string ChannelType { get; }
	string DisplayName { get; }
	Task StartAsync(ChannelContext context, CancellationToken cancellation_token);
	Task StopAsync();
	Task<DeliveryReceipt> SendAsync(OutboundMessage message, CancellationToken cancellation_token);
	ChannelStatus GetStatus();
	Task ReconnectAsync();
}

public sealed class ToolDefinition {
	public required string Name { get; init; }
	public required string Provider { get; init; }
	public required string Category { get; init; }
	public required string Description { get; init; }
	public required JsonObject InputSchema { get; init; }
	public IReadOnlyList<string> Constraints { get; init; } = [];
	public bool Enabled { get; init; } = true;
}

public interface IToolProvider {
	string Name { get; }
	IReadOnlyList<ToolDefinition> GetTools();
	Task<JsonNode?> InvokeAsync(string name, JsonObject arguments, CancellationToken cancellation_token);
}

public sealed class PluginHost(IEnumerable<IChannelPlugin> channels, IEnumerable<IToolProvider> providers, ChannelContext context, RuntimeConfig config) {
	private readonly Dictionary<string, IChannelPlugin> Channels = channels.ToDictionary(plugin => plugin.ChannelId);
	private readonly ConcurrentDictionary<string, bool> Enabled = new();
	private readonly SemaphoreSlim Lifecycle = new(1);
	private readonly IToolProvider[] Providers = [.. providers];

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

	public Task<JsonNode?> InvokeAsync(string name, JsonObject arguments, CancellationToken cancellation_token) {
		IToolProvider provider = AvailableProviders().SingleOrDefault(candidate => candidate.GetTools().Any(tool => tool.Name == name && tool.Enabled)) ?? throw DomainError.Missing();
		return provider.InvokeAsync(name, arguments, cancellation_token);
	}

	public async Task SetAsync(string id, bool enabled, CancellationToken cancellation_token) {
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
			using SqlSession session = context.Database.Open();
			session.Execute("INSERT INTO kv_config VALUES($p0,$p1,$p2) ON CONFLICT(key) DO UPDATE SET value_json=excluded.value_json,updated_at=excluded.updated_at", "channel:" + id, enabled ? "true" : "false", context.Database.Now);
		}
		finally {
			Lifecycle.Release();
		}
	}

	public async Task StartAsync(CancellationToken cancellation_token) {
		using SqlSession session = context.Database.Open();
		foreach (IChannelPlugin plugin in Channels.Values) {
			JsonObject? saved = session.One("SELECT value_json FROM kv_config WHERE key=$p0", "channel:" + plugin.ChannelId);
			bool enabled = (bool?)saved?["value"] ?? (bool?)context.Settings[plugin.ChannelId]?["Enabled"] ?? (bool?)context.Settings[plugin.ChannelType]?["Enabled"] ?? false;
			await SetAsync(plugin.ChannelId, enabled, cancellation_token);
		}
	}

	public async Task StopAsync() {
		foreach (IChannelPlugin plugin in Channels.Values.Where(plugin => IsEnabled(plugin.ChannelId))) {
			await plugin.StopAsync();
			Enabled[plugin.ChannelId] = false;
		}
	}
}
