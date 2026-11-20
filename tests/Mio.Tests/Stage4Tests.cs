using System.Net.Http.Json;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Channels;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Mio.Core;
using Mio.Core.Chat;
using Mio.Core.Domain;
using Mio.Core.Engine;
using Mio.Core.Initiative;
using Mio.Core.Migration;
using Mio.Core.Plugins;
using Mio.Core.Security;
using Mio.Core.Storage;
using Xunit;

namespace Mio.Tests;

public sealed class Stage4Tests {
	private static string AssemblyPath => Path.Combine(AppContext.BaseDirectory, "Mio.Channels.Qq.dll");

	[Fact]
	public async Task HostWorksWithoutChannelAssemblies() {
		foreach (var assembly in new[] { typeof(Database).Assembly, typeof(Mio.Host.Program).Assembly }) {
			Assert.DoesNotContain(assembly.GetReferencedAssemblies(), reference => reference.Name == "Mio.Channels.Qq");
		}
		await using var host = new TestHost();
		using HttpClient owner = await host.LoginAsync("owner");
		Assert.Empty((await owner.GetFromJsonAsync<JsonObject>("/api/channels"))!["items"]!.AsArray());
		(await owner.PostAsJsonAsync("/api/conversations/conv:owner/messages", new { ClientMsgId = Database.Id(), Text = "hello" }, Database.Json)).EnsureSuccessStatusCode();
		(await owner.GetAsync("/api/approvals")).EnsureSuccessStatusCode();
		Assert.Empty(host.Services.GetRequiredService<ContextBuilder>().Memories("scope:owner", ""));
	}

	private static Dictionary<string, string> FileHashes(string source) {
		return Directory.GetFiles(source, "*", SearchOption.AllDirectories).ToDictionary(path => Path.GetRelativePath(source, path), path => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))));
	}

	private static void LegacyDatabase(string path, string sql) {
		using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString());
		connection.Open();
		using SqliteCommand command = connection.CreateCommand();
		command.CommandText = sql;
		command.ExecuteNonQuery();
	}

	[Fact]
	public async Task ImportPreservesSourceIdentityAndOwnerHistory() {
		var engine = new Stage3Tests.FakeEngine();
		await using var host = new TestHost(services => services.AddSingleton<IAgentEngine>(engine));
		Database db = host.Db;
		string source = Path.Combine(host.State, "legacy");
		string memory = Path.Combine(source, "memory-service");
		Directory.CreateDirectory(memory);
		LegacyDatabase(Path.Combine(memory, "memory.sqlite"), """
			CREATE TABLE records(id TEXT, rev INTEGER, subject TEXT, body TEXT, kind TEXT, tier TEXT, source TEXT, from_at INTEGER, end_at INTEGER, saved INTEGER, state TEXT);
			CREATE TABLE persona_reasons(rev INTEGER PRIMARY KEY, reason TEXT);
			INSERT INTO records(id,rev,body,saved,state) VALUES ('persona',2,'latest',1760000000,'active'),('persona',1,'first',1750000000,'active'),
			('coffee',1,'black coffee',1750000000,'active'),('tea',1,'old tea',1750000000,'active'),('tea',2,'suppressed tea',1760000000,'blocked');
			INSERT INTO persona_reasons VALUES(1,'original'),(2,'edit');
			""");
		byte[] image = [137, 80, 78, 71, 13, 10, 26, 10];
		File.WriteAllBytes(Path.Combine(memory, "persona-reference.png"), image);
		string fixture = Path.Combine(host.State, "fixture.sqlite");
		LegacyDatabase(fixture, """
			CREATE TABLE messages(id TEXT PRIMARY KEY, phase TEXT, arrived INTEGER, local INTEGER, record TEXT, generated TEXT);
			INSERT INTO messages VALUES('one','done',1760000000,0,'{"Event":{"Source":{"Module":"qq","Conversation":"private:101"},"Payload":{"message":[{"type":"text","data":{"text":"yesterday archive"}}]}}}',NULL),
			('two','done',1760000001,0,'{"Event":{"Source":{"Module":"qq","Conversation":"group:12"},"Payload":{"message":[{"type":"text","data":{"text":"group"}}]}}}',NULL),
			('three','done',1760000002,0,'{"Event":{"Source":{"Module":"qq","Conversation":"private:202"},"Payload":{"message":[{"type":"text","data":{"text":"other"}}]}}}',NULL);
			""");
		var accounts = new JsonObject();
		byte[] salt = RandomNumberGenerator.GetBytes(16);
		byte[] hash = Rfc2898DeriveBytes.Pbkdf2("legacy pass", salt, 210000, HashAlgorithmName.SHA256, 32);
		foreach (var account in new[] { ("root", 0, 0), ("alice", 1, 101), ("bob", 1, 202), ("carol", 3, 303), ("dan", 5, 404) }) {
			accounts[account.Item1] = JsonSerializer.SerializeToNode(new { Level = account.Item2, Salt = salt, Hash = hash, Qq = account.Item3 == 0 ? (int?)null : account.Item3, Group = account.Item3 == 101 ? (int?)12 : null });
		}
		File.WriteAllText(Path.Combine(source, "web-accounts.json"), accounts.ToJsonString());
		using var writer = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = fixture, Pooling = false }.ToString());
		writer.Open();
		using (SqliteCommand pending = writer.CreateCommand()) {
			pending.CommandText = """
				PRAGMA journal_mode=WAL;
				INSERT INTO messages VALUES('four','done',1760000003,1,'{"Event":{"Source":{"Module":"local","Conversation":"owner"},"Payload":{"message":[{"type":"text","data":{"text":"local message"}}]}}}',NULL);
				""";
			pending.ExecuteNonQuery();
		}
		foreach (string suffix in new[] { "", "-wal" }) {
			using var original = new FileStream(fixture + suffix, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
			using FileStream output = File.Create(Path.Combine(source, "messages.sqlite" + suffix));
			original.CopyTo(output);
		}
		writer.Close();
		var before = FileHashes(source);
		var migrator = new FishAgentMigrator(db);
		MigrationReport first = migrator.Import(source);
		MigrationReport second = migrator.Import(source);
		Assert.Equal(before, FileHashes(source));
		Assert.Equal(new[] { 2, 2, 2, 5, 4, 1, 1 }, new[] { first.Persona, first.Facts, first.Messages, first.Accounts, first.Bindings, first.Groups, first.ReferenceImage }.Select(count => count.Imported));
		Assert.All(new[] { second.Persona, second.Facts, second.Messages, second.Accounts, second.Bindings, second.Groups, second.ReferenceImage }, count => Assert.Equal(0, count.Imported));
		Assert.Equal(image, File.ReadAllBytes(Path.Combine(host.State, "persona-reference.png")));
		using SqlSession session = db.Open();
		List<JsonObject> versions = session.Rows("SELECT * FROM persona_versions WHERE editor_kind='migration' ORDER BY version");
		Assert.Equal(new[] { "first", "latest" }, versions.Select(row => row.Required("body")));
		Assert.Equal(new[] { "original", "edit" }, versions.Select(row => row.Required("reason")));
		Assert.Equal(1, session.Count("SELECT count(*) FROM memory_facts WHERE state='disabled' AND body='suppressed tea'"));
		Assert.Equal(1, session.Count("SELECT count(*) FROM messages WHERE platform_event_id='fish-mig:one' AND conversation_id='conv:owner' AND created_at=$p0", Database.Format(DateTimeOffset.FromUnixTimeSeconds(1760000000))));
		Assert.Equal(1, session.Count("SELECT count(*) FROM messages_fts WHERE messages_fts MATCH 'archive'"));
		Assert.Equal(1, session.Count("SELECT count(*) FROM conversations WHERE kind='group' AND external_conversation_id='group:12' AND channel_type='qq'"));
		var identities = new IdentityRepository(db);
		foreach (var item in new[] { ("root", "root"), ("alice", "owner"), ("bob", "trusted"), ("carol", "trusted"), ("dan", "guest") }) {
			Account account = Assert.IsType<Account>(identities.Authenticate(item.Item1, "legacy pass"));
			Assert.Equal(item.Item2, account.Role);
			Assert.Equal(salt, account.PasswordSalt);
			Assert.Equal(hash, account.PasswordHash);
			if (account.PersonId is not null) {
				Assert.Equal(1, session.Count("SELECT count(*) FROM channel_bindings WHERE person_id=$p0 AND external_user_id=$p1 AND channel_instance_id='qq-main' AND active=1", account.PersonId, accounts[item.Item1]!["Qq"]!.ToString()));
			}
		}
		JsonNode? history = null;
		engine.Tools = async (request, token) => {
			history = await request.InvokeAsync("history_search", new JsonObject { ["query"] = "archive" }, token);
		};
		await host.Services.GetRequiredService<InitiativeScheduler>().TriggerNowAsync(CancellationToken.None);
		JsonObject input = Assert.Single(engine.Inputs);
		Assert.Contains("black coffee", input["memories"]!.ToJsonString());
		Assert.DoesNotContain("suppressed tea", input.ToJsonString());
		Assert.Contains("yesterday archive", input.ToJsonString());
		Assert.Equal("yesterday archive", history![0]!["content_text"]!.ToString());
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
				["PluginAssemblies:0"] = AssemblyPath, ["Channels:qQ:eNdpoint"] = server.Urls.Single().Replace("http://", "ws://"),
				["Channels:qQ:BotId"] = "900", ["Channels:qQ:NapCatConfigPath"] = config
			});
			using HttpClient owner = await host.LoginAsync("owner");
			JsonObject channel = Assert.Single((await owner.GetFromJsonAsync<JsonObject>("/api/channels", token))!["items"]!.AsArray())!.AsObject();
			Assert.Equal("qq-main", channel.Required("channel_id"));
			async Task<bool> ToolVisibleAsync() {
				return (await owner.GetFromJsonAsync<JsonObject>("/api/tools", token))!["items"]!.AsArray().Any(tool => tool?["name"]?.ToString() == "qq_call");
			}
			Assert.False(await ToolVisibleAsync());
			using SqlSession session = host.Db.Open();
			string person = session.One("SELECT person_id FROM accounts WHERE role='owner'")!.Required("person_id");
			string guest = host.CreateAccount("guest").Required("person_id");
			IdentityRepository identities = host.Services.GetRequiredService<IdentityRepository>();
			foreach (var binding in new[] { (Person: person, User: "101"), (Person: guest, User: "202") }) {
				identities.Bind(new JsonObject { ["person_id"] = binding.Person, ["external_user_id"] = binding.User, ["channel_type"] = "qq", ["channel_instance_id"] = "qq-main" });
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
