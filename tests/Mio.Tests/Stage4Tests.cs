using System.Net.Http.Json;
using System.Net.WebSockets;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Channels;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Mio.Core.Chat;
using Mio.Core.Domain;
using Mio.Core.Plugins;
using Mio.Core.Security;
using Mio.Core.Storage;
using Xunit;

namespace Mio.Tests;

public sealed class Stage4Tests {
	private static string AssemblyPath => Path.Combine(AppContext.BaseDirectory, "Mio.Channels.QQ.dll");

	[Fact]
	public async Task HostWorksWithoutChannelAssemblies() {
		foreach (var assembly in new[] { typeof(Database).Assembly, typeof(Mio.Host.Program).Assembly }) {
			Assert.DoesNotContain(assembly.GetReferencedAssemblies(), reference => reference.Name == "Mio.Channels.QQ");
		}
		await using var host = new TestHost();
		using HttpClient owner = await host.LoginAsync("owner");
		Assert.Empty((await owner.GetFromJsonAsync<JsonObject>("/api/channels"))!["items"]!.AsArray());
		(await owner.PostAsJsonAsync("/api/conversations/conv:owner/messages", new { ClientMsgId = Database.Id(), Text = "hello" }, Database.Json)).EnsureSuccessStatusCode();
		(await owner.GetAsync("/api/approvals")).EnsureSuccessStatusCode();
		Assert.Empty(host.Services.GetRequiredService<ContextBuilder>().Memories("scope:owner", ""));
	}

	[Fact]
	public async Task LoadedChannelTracksWebSocketAndToolLifecycle() {
		using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(25));
		CancellationToken token = deadline.Token;
		var builder = WebApplication.CreateSlimBuilder();
		builder.WebHost.UseUrls("http://127.0.0.1:0");
		await using WebApplication server = builder.Build();
		server.UseWebSockets();
		var sockets = Channel.CreateUnbounded<(WebSocket Socket, string Header)>();
		var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		server.Map("/", async (HttpContext ctx) => {
			using WebSocket socket = await ctx.WebSockets.AcceptWebSocketAsync();
			await sockets.Writer.WriteAsync((socket, ctx.Request.Headers.Authorization.ToString()));
			await done.Task;
		});
		await server.StartAsync(token);
		string config = Path.Combine(AppContext.BaseDirectory, Database.Id() + ".json");
		File.WriteAllText(config, """{"network":{"webSocketServers":[{"enable":true,"token":"test-secret"}]}}""");
		try {
			await using var host = new TestHost(settings: new Dictionary<string, string?> {
				["PluginAssemblies:0"] = AssemblyPath, ["Channels:QQ:Endpoint"] = server.Urls.Single().Replace("http://", "ws://"),
				["Channels:QQ:BotId"] = "900", ["Channels:QQ:NapCatConfigPath"] = config
			});
			using HttpClient owner = await host.LoginAsync("owner");
			JsonObject channel = Assert.Single((await owner.GetFromJsonAsync<JsonObject>("/api/channels", token))!["items"]!.AsArray())!.AsObject();
			Assert.Equal("qq-main", channel.Required("channel_id"));
			async Task<bool> ToolVisibleAsync() {
				return (await owner.GetFromJsonAsync<JsonObject>("/api/tools", token))!["items"]!.AsArray().Any(tool => tool?["name"]?.ToString() == "qq_call");
			}
			Assert.False(await ToolVisibleAsync());
			using SqlSession session = host.Db.Open();
			Assert.Null(session.One("SELECT value_json FROM kv_config WHERE key='channel:qq-main'"));
			string person = session.One("SELECT person_id FROM accounts WHERE role='owner'")!.Required("person_id");
			string guest = host.CreateAccount("guest").Required("person_id");
			IdentityRepository identities = host.Services.GetRequiredService<IdentityRepository>();
			foreach (var binding in new[] { (Person: person, User: "101", Instance: "qq-main"), (Person: guest, User: "202", Instance: "default") }) {
				identities.Bind(new JsonObject { ["person_id"] = binding.Person, ["external_user_id"] = binding.User, ["channel_type"] = "qq", ["channel_instance_id"] = binding.Instance });
			}
			session.Execute("INSERT INTO conversations(conversation_id,kind,isolation_scope_id,title,channel_type,external_conversation_id,created_at,updated_at) VALUES('conv:group:qq:12','group','scope:group:qq:12','test','qq','group:12',$p0,$p0)", host.Db.Now);
			string approval = host.Services.GetRequiredService<ApprovalService>().Request(null, "example", [], "test", "test", false, host.Clock.Instant.AddMinutes(5)).Required("approval_id");
			const string ROUTE = "/api/channels/qq-main";
			(await owner.PostAsJsonAsync(ROUTE + "/toggle", new { Enabled = true }, token)).EnsureSuccessStatusCode();
			Assert.True(await ToolVisibleAsync());
			(WebSocket socket, string header) = await sockets.Reader.ReadAsync(token);
			Assert.Equal("Bearer test-secret", header);
			async Task<JsonObject> ReadAsync() {
				byte[] buffer = new byte[4096];
				var frame = await socket.ReceiveAsync(buffer.AsMemory(), token);
				return JsonNode.Parse(buffer.AsSpan(0, frame.Count))!.AsObject();
			}
			async Task WriteAsync(object data) {
				await socket.SendAsync(JsonSerializer.SerializeToUtf8Bytes(data, Database.Json).AsMemory(), WebSocketMessageType.Text, true, token);
			}
			JsonObject login = await ReadAsync();
			Assert.Equal("get_login_info", login.Required("action"));
			await WriteAsync(new { Echo = login["echo"], Status = "ok", Retcode = 0, Data = new { UserId = 900 } });
			async Task EventAsync(int id, int sender, string kind, string text, string card = "") {
				await WriteAsync(new { PostType = "message", SelfId = 900, MessageType = kind, UserId = sender, GroupId = 12, MessageId = id, Message = new[] { new { Type = "text", Data = new { Text = text } } }, Sender = new { Card = card, Nickname = "nickname" } });
			}
			await EventAsync(1, 101, "private", "yesterday");
			await EventAsync(2, 101, "group", "hello", "card");
			await EventAsync(3, 202, "group", "world");
			await EventAsync(4, 444, "private", "stranger");
			await EventAsync(5, 101, "private", "/批准 " + approval);
			await EventAsync(6, 202, "private", "guest message");
			while (session.Count("SELECT count(*) FROM messages WHERE platform_event_id='6'") == 0) {
				await Task.Delay(10, token);
			}
			Assert.Equal(2, session.Count("SELECT count(*) FROM messages WHERE conversation_id='conv:owner' AND source_channel='qq' AND sender_person_id=$p0", person));
			Assert.Equal(1, session.Count("SELECT count(*) FROM messages WHERE conversation_id=$p0 AND content_text='guest message'", "conv:person:" + guest));
			Assert.Equal(0, session.Count("SELECT count(*) FROM messages WHERE content_text='stranger'"));
			List<JsonObject> speakers = session.Rows("SELECT * FROM messages WHERE conversation_id='conv:group:qq:12' ORDER BY rowid");
			Assert.Equal(new[] { person, guest }, speakers.Select(row => row.Required("sender_person_id")));
			Assert.Equal(new[] { "101", "202" }, speakers.Select(row => row.Required("sender_external_id")));
			Assert.Equal(new[] { "card", "nickname" }, speakers.Select(row => row.Required("sender_display_name")));
			Assert.Equal("pending", session.One("SELECT status FROM approvals WHERE approval_id=$p0", approval)!.Required("status"));
			PluginHost plugins = host.Services.GetRequiredService<PluginHost>();
			IChannelPlugin plugin = plugins.Get("qq-main");
			var message = new OutboundMessage { MessageId = "out", ConversationId = "conv:owner", TargetAddress = "private:101", Text = "reply" };
			Task<DeliveryReceipt> sending = plugin.SendAsync(message, token);
			JsonObject send = await ReadAsync();
			Assert.Equal("send_private_msg", send.Required("action"));
			Assert.Equal("101", send["params"]!["user_id"]!.ToString());
			await WriteAsync(new { Echo = send["echo"], Status = "ok", Retcode = 0, Data = new { MessageId = 77 } });
			DeliveryReceipt receipt = await sending;
			Assert.Equal("accepted", receipt.Status);
			Assert.Equal("77", receipt.PlatformMessageId);
			Task<JsonNode?> call = plugins.InvokeAsync("qq_call", new JsonObject { ["action"] = "get_status", ["parameters"] = new JsonObject() }, token);
			send = await ReadAsync();
			Assert.Equal("get_status", send.Required("action"));
			await WriteAsync(new { Echo = send["echo"], Status = "ok", Retcode = 0 });
			Assert.Equal("ok", (await call)!["status"]!.ToString());
			await Assert.ThrowsAsync<DomainError>(() => plugins.InvokeAsync("qq_call", new JsonObject { ["action"] = "get_cookies", ["parameters"] = new JsonObject() }, token));
			sending = plugin.SendAsync(message, token);
			await ReadAsync();
			await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, token);
			Assert.Equal("uncertain", (await sending).Status);
			(socket, _) = await sockets.Reader.ReadAsync(token);
			Assert.Equal("get_login_info", (await ReadAsync()).Required("action"));
			(await owner.PostAsJsonAsync(ROUTE + "/toggle", new { Enabled = false }, token)).EnsureSuccessStatusCode();
			Assert.Equal("offline", plugin.GetStatus().State);
			Assert.Equal("failed", (await plugin.SendAsync(message, token)).Status);
			Assert.False(await ToolVisibleAsync());
		}
		finally {
			done.TrySetResult();
			File.Delete(config);
			await server.StopAsync();
		}
	}
}
