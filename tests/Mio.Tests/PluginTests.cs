using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Mio.Core.Domain;
using Mio.Core.Plugins;
using Mio.Core.Storage;
using Xunit;

namespace Mio.Tests;

public sealed class PluginTests {
	internal sealed class SampleChannel : IChannelPlugin, IToolProvider {
		public string ChannelId => "sample-main";
		public string ChannelType => "sample";
		public string DisplayName => "Sample";
		public string Name => ChannelId;
		public bool Online { get; private set; }
		public List<OutboundMessage> Sent { get; } = [];

		public Task StartAsync(ChannelContext context, CancellationToken cancellation_token) {
			Online = true;
			return Task.CompletedTask;
		}

		public Task StopAsync() {
			Online = false;
			return Task.CompletedTask;
		}

		public Task ReconnectAsync() {
			return Task.CompletedTask;
		}

		public ChannelStatus GetStatus() {
			return new(Online ? "connected" : "offline", "");
		}

		public Task<DeliveryReceipt> SendAsync(OutboundMessage message, CancellationToken cancellation_token) {
			Sent.Add(message);
			return Task.FromResult(new DeliveryReceipt("accepted", "platform-id", "平台已接收", null));
		}

		public IReadOnlyList<ToolDefinition> GetTools() {
			return [new() { Name = "sample_info", Provider = Name, Category = "channel", Description = "样例通道", InputSchema = new JsonObject { ["type"] = "object" } }];
		}

		public Task<JsonNode?> InvokeAsync(string name, JsonObject arguments, CancellationToken cancellation_token) {
			return Task.FromResult<JsonNode?>(JsonValue.Create(ChannelId));
		}
	}

	[Fact]
	public async Task ChannelLifecycleControlsToolsAndDeliveryReceipts() {
		var plugin = new SampleChannel();
		await using var host = new TestHost(services => services.AddSingleton<IChannelPlugin>(plugin));
		using HttpClient owner = await host.LoginAsync("owner");
		string route = "/api/channels/sample-main";
		Assert.DoesNotContain((await owner.GetFromJsonAsync<JsonObject>("/api/tools"))!["items"]!.AsArray(), tool => (string?)tool?["name"] == "sample_info");
		(await owner.PostAsJsonAsync(route + "/toggle", new { Enabled = true }, Database.Json)).EnsureSuccessStatusCode();
		Assert.True(plugin.Online);
		(await owner.PostAsync(route + "/reconnect", null)).EnsureSuccessStatusCode();
		Assert.Contains((await owner.GetFromJsonAsync<JsonObject>("/api/tools"))!["items"]!.AsArray(), tool => (string?)tool?["name"] == "sample_info");
		PluginHost registry = host.Services.GetRequiredService<PluginHost>();
		Assert.Equal("sample-main", (string?)await registry.InvokeAsync("sample_info", [], CancellationToken.None));
		HttpResponseMessage accepted = await owner.PostAsJsonAsync("/api/conversations/conv:owner/messages", new { ClientMsgId = Database.Id(), Text = "delivery" }, Database.Json);
		JsonObject envelope = (await accepted.Content.ReadFromJsonAsync<JsonObject>())!;
		using SqlSession session = host.Db.Open();
		string id = Database.Id();
		session.Execute("INSERT INTO deliveries(delivery_id,message_id,conversation_id,channel_type,channel_instance_id,target_address,status,created_at,updated_at) VALUES($p0,$p1,'conv:owner','sample','sample-main','recipient','failed',$p2,$p2)", id, envelope["message"]!["message_id"], host.Db.Now);
		HttpResponseMessage retry = await owner.PostAsync("/api/deliveries/" + id + "/retry", null);
		retry.EnsureSuccessStatusCode();
		Assert.Equal("accepted", (await retry.Content.ReadFromJsonAsync<JsonObject>())!.Required("status"));
		Assert.Equal("delivery", Assert.Single(plugin.Sent).Text);
		Assert.Equal(HttpStatusCode.Conflict, (await owner.PostAsync("/api/deliveries/" + id + "/retry", null)).StatusCode);
		(await owner.PostAsJsonAsync(route + "/toggle", new { Enabled = false }, Database.Json)).EnsureSuccessStatusCode();
		Assert.False(plugin.Online);
		Assert.DoesNotContain((await owner.GetFromJsonAsync<JsonObject>("/api/tools"))!["items"]!.AsArray(), tool => (string?)tool?["name"] == "sample_info");
	}
}
