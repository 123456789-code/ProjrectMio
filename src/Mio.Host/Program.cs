using System.Net;
using System.Security.Claims;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.FileProviders;
using Mio.Core;
using Mio.Core.Chat;
using Mio.Core.Tools;
using Mio.Core.Migration;
using Mio.Core.Memory;
using Mio.Core.Initiative;
using Mio.Core.Domain;
using Mio.Core.Engine;
using Mio.Core.Plugins;
using Mio.Core.Security;
using Mio.Core.Storage;

namespace Mio.Host;

public partial class Program {
	public static async Task<int> Main(string[] args) {
		bool has_command = args.Length > 0 && !args[0].StartsWith('-');
		string command = has_command ? args[0] : "run";
		if (command == "mcp-bridge") {
			return await McpBridge.RunAsync();
		}
		var builder = WebApplication.CreateBuilder(command == "run" ? (has_command ? args[1..] : args) : []);
		builder.Logging.ClearProviders().AddJsonConsole();
		builder.Configuration.AddJsonFile(Arg(args, "--tray-config") ?? "mio.local.json", optional: true).AddEnvironmentVariables().AddEnvironmentVariables("MIO_");
		if (command == "import-fish") {
			string source = Arg(args, "--source") ?? throw new ArgumentException("缺少 --source");
			string state = builder.Configuration["StateDirectory"] ?? new MioConfiguration().StateDirectory;
			FishAgentMigrator.CheckDestination(source, state);
			var migrator = new FishAgentMigrator(new Database(state, TimeProvider.System));
			Console.WriteLine(JsonSerializer.Serialize(migrator.Import(source), Database.Json));
			return 0;
		}
		builder.WebHost.UseUrls(builder.Configuration["ListenUrl"] ?? new MioConfiguration().ListenUrl);
		builder.Services.AddSingleton(services => services.GetRequiredService<IConfiguration>().Get<MioConfiguration>() ?? new MioConfiguration());
		builder.Services.AddSingleton(TimeProvider.System);
		builder.Services.AddSingleton(services => new Database(services.GetRequiredService<MioConfiguration>().StateDirectory, services.GetRequiredService<TimeProvider>()));
		builder.Services.AddSingleton(services => TimeZoneInfo.FindSystemTimeZoneById(services.GetRequiredService<MioConfiguration>().TimeZone));
		builder.Services.AddSingleton<IdentityRepository>();
		builder.Services.AddSingleton<AuditService>();
		builder.Services.AddSingleton<ChatRepository>();
		builder.Services.AddSingleton<RuntimeConfig>();
		builder.Services.AddSingleton<ApprovalService>();
		builder.Services.AddSingleton<QuotaService>();
		foreach (IChannelPlugin plugin in PluginLoader.Load(builder.Configuration.GetSection("PluginAssemblies").Get<string[]>() ?? [])) {
			builder.Services.AddSingleton(plugin);
		}
		builder.Services.AddSingleton<PluginHost>();
		builder.Services.AddSingleton(services => new ChannelContext(services.GetRequiredService<Database>(), ChannelSettings(services.GetRequiredService<IConfiguration>().GetSection("Channels")).AsObject()));
		builder.Services.AddSingleton<SocketHub>();
		builder.Services.AddSingleton(services => TraySecret.Create(services.GetRequiredService<Database>()));
		builder.Services.AddSingleton<TrayTickets>();
		builder.Services.AddSingleton<HttpClient>();
		builder.Services.AddSingleton<ContextBuilder>();
		builder.Services.AddSingleton<ChatOrchestrator>();
		builder.Services.AddSingleton<MemoryConsolidator>();
		builder.Services.AddSingleton<InitiativeScheduler>();
		builder.Services.AddSingleton<IRealtimeSink>(services => services.GetRequiredService<SocketHub>());
		builder.Services.AddSingleton<IToolProvider, HostNativeToolProvider>();
		builder.Services.AddSingleton<IToolProvider, TerritoryToolProvider>();
		builder.Services.AddSingleton<IToolProvider, ShellToolProvider>();
		builder.Services.AddSingleton<IToolProvider, WebToolProvider>();
		builder.Services.AddSingleton<IToolProvider, PythonToolProvider>();
		builder.Services.AddSingleton<McpBridge>();
		builder.Services.AddSingleton<IAgentEngine>(services => {
			MioConfiguration settings = services.GetRequiredService<MioConfiguration>();
			McpBridge bridge = services.GetRequiredService<McpBridge>();
			return settings.Engine.Provider switch {
				"deepseek-api" => new DeepSeekApiEngine(settings.Engine, services.GetRequiredService<HttpClient>()),
				"dsh-acp" => new DshAcpEngine(services.GetRequiredService<Database>(), settings, services.GetRequiredService<ApprovalService>(), bridge.Mount, bridge.Release),
				_ => throw new InvalidOperationException("未知引擎 " + settings.Engine.Provider)
			};
		});
		builder.Services.AddSingleton<IEngineControl, EngineControlService>();
		builder.Services.AddSingleton<HostControl>();
		builder.Services.AddSingleton<HostLog>();
		builder.Services.AddSingleton<ILoggerProvider>(services => services.GetRequiredService<HostLog>());
		builder.Services.AddHostedService<ChannelLifetime>();
		builder.Services.AddHostedService<BackgroundLoops>();
		builder.Services.AddDataProtection().SetApplicationName("ProjectMio");
		builder.Services.AddOptions<Microsoft.AspNetCore.DataProtection.KeyManagement.KeyManagementOptions>().Configure<Database>((options, db) => options.XmlRepository = new KeyRepository(db));
		builder.Services.ConfigureHttpJsonOptions(options => options.SerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower);
		builder.Services.Configure<Microsoft.AspNetCore.Http.Features.FormOptions>(options => options.MemoryBufferThreshold = 20 * 1024 * 1024);
		builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme).AddCookie(options => {
			options.Cookie.Name = "mio_session";
			options.Cookie.Path = "/";
			options.Cookie.HttpOnly = true;
			options.Cookie.SameSite = SameSiteMode.Lax;
			options.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
			options.Events.OnRedirectToLogin = context => Access.Error(context.HttpContext, new DomainError(401, "UNAUTHENTICATED", "请先登录"));
			options.Events.OnRedirectToAccessDenied = context => Access.Error(context.HttpContext, DomainError.Forbidden());
			options.Events.OnValidatePrincipal = context => {
				if (!Access.Current(context.HttpContext.RequestServices.GetRequiredService<Database>(), context.Principal!)) {
					context.RejectPrincipal();
				}
				return Task.CompletedTask;
			};
		});
		builder.Services.AddAuthorization();
		await using WebApplication app = builder.Build();
		if (command is "init-root" or "init-owner") {
			string role = command[5..];
			string username = Arg(args, "--username") ?? Prompt("用户名");
			string password = Arg(args, "--password") ?? Prompt("密码", true);
			JsonObject profile = app.Services.GetRequiredService<IdentityRepository>().Create(new JsonObject { ["role"] = role, ["username"] = username, ["password"] = password, ["display_name"] = Arg(args, "--display-name"), ["preferred_name"] = Arg(args, "--preferred-name") }, true);
			Console.WriteLine(profile.ToJsonString());
			return 0;
		}
		if (command != "run") {
			Console.Error.WriteLine("Mio.Host init-root | init-owner [--username NAME] [--password PASSWORD] | import-fish --source DIR | run");
			return 1;
		}
		Configure(app);
		HostControl control = app.Services.GetRequiredService<HostControl>();
		if (Arg(args, "--tray-config") is not null) {
			_ = Task.Run(async () => {
				await Console.In.ReadLineAsync();
				app.Lifetime.StopApplication();
			});
		}
		await app.RunAsync();
		return control.ExitCode;
	}

	private static JsonNode ChannelSettings(IConfigurationSection section) {
		IConfigurationSection[] children = [.. section.GetChildren()];
		if (children.Length == 0 && section.Value is string value) {
			return bool.TryParse(value, out bool flag) ? JsonValue.Create(flag)! : JsonValue.Create(value)!;
		}
		if (children.Length > 0 && children.All(child => int.TryParse(child.Key, out _))) {
			return new JsonArray([.. children.Select(ChannelSettings)]);
		}
		var node = new JsonObject(new JsonNodeOptions { PropertyNameCaseInsensitive = true });
		foreach (IConfigurationSection child in children) {
			node[child.Key] = ChannelSettings(child);
		}
		return node;
	}

	private static string? Arg(string[] args, string name) {
		int index = Array.IndexOf(args, name);
		return index >= 0 && index + 1 < args.Length ? args[index + 1] : null;
	}

	private static string Prompt(string title, bool secret = false) {
		Console.Write(title + "：");
		if (!secret || Console.IsInputRedirected) {
			return Console.ReadLine() ?? "";
		}
		var value = new System.Text.StringBuilder();
		while (true) {
			ConsoleKeyInfo key = Console.ReadKey(true);
			if (key.Key == ConsoleKey.Enter) {
				Console.WriteLine();
				return value.ToString();
			}
			if (key.Key == ConsoleKey.Backspace && value.Length > 0) {
				value.Length--;
			}
			else if (!char.IsControl(key.KeyChar)) {
				value.Append(key.KeyChar);
			}
		}
	}

	private static void Configure(WebApplication app) {
		MioConfiguration settings = app.Services.GetRequiredService<MioConfiguration>();
		app.Use(async (context, next) => {
			try {
				if (context.Request.Path.StartsWithSegments("/internal/mcp") || context.Request.Path.StartsWithSegments("/api/auth/tray-ticket", StringComparison.OrdinalIgnoreCase) || context.Request.Path.StartsWithSegments("/api/auth/ticket", StringComparison.OrdinalIgnoreCase)) {
					Access.RequireLocal(context);
				}
				await next(context);
			}
			catch (Exception error) when (!context.Response.HasStarted) {
				DomainError failure = error switch {
					DomainError domain => domain,
					JsonException or FormatException or BadHttpRequestException or InvalidDataException => DomainError.Invalid("请求格式无效"),
					SqliteException { SqliteExtendedErrorCode: 2067 or 1555 } => DomainError.Conflict("记录已存在"),
					SqliteException { SqliteErrorCode: 19 } => DomainError.Invalid("字段或关联记录无效"),
					_ => new(500, "INTERNAL_ERROR", "服务端处理失败")
				};
				if (failure.Status == 500) {
					app.Logger.LogError(error, "请求处理失败");
				}
				context.Response.Clear();
				await Access.Error(context, failure);
			}
		});
		if (settings.TrustForwardedHeaders) {
			var forwarded = new ForwardedHeadersOptions { ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedHost | ForwardedHeaders.XForwardedProto };
			forwarded.KnownIPNetworks.Clear();
			forwarded.KnownProxies.Clear();
			app.UseForwardedHeaders(forwarded);
		}
		app.UseWebSockets();
		string[] origins = settings.PublicOrigins;
		app.Use(async (context, next) => {
			HttpRequest request = context.Request;
			bool mutation = !(HttpMethods.IsGet(request.Method) || HttpMethods.IsHead(request.Method) || HttpMethods.IsOptions(request.Method));
			bool socket_origin = context.WebSockets.IsWebSocketRequest && request.Headers.ContainsKey("Origin");
			bool tray_ticket = request.Path.StartsWithSegments("/api/auth/tray-ticket", StringComparison.OrdinalIgnoreCase);
			if (request.Path.StartsWithSegments("/api") && !tray_ticket && (mutation || socket_origin)) {
				string origin = request.Headers.Origin.ToString();
				bool local = Uri.TryCreate(origin, UriKind.Absolute, out Uri? uri) && uri.IsLoopback && string.Equals(origin, request.Scheme + "://" + request.Host, StringComparison.OrdinalIgnoreCase);
				if (!local && !origins.Contains(origin, StringComparer.OrdinalIgnoreCase)) {
					throw DomainError.Forbidden();
				}
			}
			await next(context);
		});
		app.UseAuthentication();
		app.UseAuthorization();
		app.UseStatusCodePages(async status => {
			int code = status.HttpContext.Response.StatusCode;
			await Access.Error(status.HttpContext, new DomainError(code, code switch { 401 => "UNAUTHENTICATED", 403 => "FORBIDDEN", 404 => "NOT_FOUND", _ => "HTTP_ERROR" }, code == 401 ? "请先登录" : ReasonPhrases.GetReasonPhrase(code)));
		});
		app.MapPost("/internal/mcp", (HttpContext ctx, McpBridge bridge) => bridge.HandleAsync(ctx));
		app.MapGroup("/api").RequireAuthorization().MapAuthenticated();
		AuthApi.MapPublic(app);
		string web = Path.GetFullPath(settings.WebDistPath);
		if (Directory.Exists(web)) {
			var files = new PhysicalFileProvider(web);
			app.Lifetime.ApplicationStopped.Register(files.Dispose);
			app.UseDefaultFiles(new DefaultFilesOptions { FileProvider = files });
			app.UseStaticFiles(new StaticFileOptions { FileProvider = files });
		}
	}
}

internal static class Access {
	public static string Role(this HttpContext context) {
		return context.User.FindFirstValue(ClaimTypes.Role)!;
	}

	public static string AccountId(this HttpContext context) {
		return context.User.FindFirstValue(ClaimTypes.NameIdentifier)!;
	}

	public static string Username(this HttpContext context, Database? db = null) {
		string? name = context.User.FindFirstValue(ClaimTypes.Name);
		if (!string.IsNullOrEmpty(name)) {
			return name;
		}
		if (db is not null) {
			using SqlSession session = db.Open();
			return session.One("SELECT username FROM accounts WHERE account_id=$p0", context.AccountId())?.Optional("username") ?? context.Role();
		}
		return context.Role();
	}

	public static string? PersonId(this HttpContext context) {
		return context.User.FindFirstValue("person_id");
	}

	public static bool Current(Database db, ClaimsPrincipal user) {
		using SqlSession session = db.Open();
		return session.Count("SELECT count(*) FROM accounts WHERE account_id=$p0 AND session_epoch=$p1 AND disabled=0", user.FindFirstValue(ClaimTypes.NameIdentifier), user.FindFirstValue("session_epoch")) == 1;
	}

	public static void RequireLocal(HttpContext context) {
		IPAddress? peer = context.Connection.RemoteIpAddress;
		if (peer is null || !IPAddress.IsLoopback(peer.IsIPv4MappedToIPv6 ? peer.MapToIPv4() : peer) || context.Request.Headers.Keys.Any(key => key.Equals("Forwarded", StringComparison.OrdinalIgnoreCase) || key.Equals("Via", StringComparison.OrdinalIgnoreCase) || key.Equals("X-Real-IP", StringComparison.OrdinalIgnoreCase) || key.StartsWith("X-Forwarded-", StringComparison.OrdinalIgnoreCase) || key.StartsWith("X-Original-", StringComparison.OrdinalIgnoreCase))) {
			throw DomainError.Forbidden();
		}
	}

	public static Task Error(HttpContext context, DomainError error) {
		context.Response.StatusCode = error.Status;
		return context.Response.WriteAsJsonAsync(new { Error = new { error.Code, error.Message, Details = (object?)null } });
	}

	public static RouteGroupBuilder Roles(this RouteGroupBuilder group, params string[] roles) {
		return group.MapGroup("").RequireAuthorization(policy => policy.RequireRole(roles));
	}
}
