using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Mio.Core.Storage;
using Mio.Host;

namespace Mio.Tests;

public sealed class TestClock : TimeProvider {
	public DateTimeOffset Instant { get; set; } = DateTimeOffset.Parse("2026-11-19T13:10:00Z");

	public override DateTimeOffset GetUtcNow() {
		return Instant;
	}
}

internal sealed class TestHost(Action<IServiceCollection>? configure = null, IReadOnlyDictionary<string, string?>? settings = null) : WebApplicationFactory<Program> {
	internal string State { get; } = Path.Combine(AppContext.BaseDirectory, "stage1-tests", Guid.NewGuid().ToString());
	internal TestClock Clock { get; } = new();
	internal TraySecret Secret { get; } = new();
	internal Database Db => Services.GetRequiredService<Database>();

	protected override IHost CreateHost(IHostBuilder builder) {
		if (settings is not null) {
			builder.ConfigureHostConfiguration(config => config.AddInMemoryCollection(settings));
		}
		return base.CreateHost(builder);
	}

	protected override void ConfigureWebHost(IWebHostBuilder builder) {
		builder.UseSetting("StateDirectory", State);
		builder.UseSetting("TrustForwardedHeaders", "true");
		builder.UseSetting("PublicOrigins:0", "https://mio.example");
		builder.ConfigureServices(services => {
			services.AddSingleton<TimeProvider>(Clock);
			services.AddSingleton(Secret);
			services.AddSingleton<IStartupFilter, TestPeer>();
			configure?.Invoke(services);
		});
	}

	private sealed class TestPeer : IStartupFilter {
		public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) {
			return app => {
				app.Use(async (ctx, proceed) => {
					ctx.Connection.RemoteIpAddress = ctx.Request.Headers.ContainsKey("Test-Remote") ? IPAddress.Parse("192.0.2.4") : IPAddress.Loopback;
					ctx.Connection.LocalPort = 18765;
					await proceed();
				});
				next(app);
			};
		}
	}

	internal JsonObject CreateAccount(string role, string? username = null) {
		return Services.GetRequiredService<IdentityRepository>().Create(new JsonObject { ["role"] = role, ["username"] = username ?? role, ["password"] = "test password", ["display_name"] = username ?? role });
	}

	internal HttpClient Client() {
		HttpClient client = CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
		client.DefaultRequestHeaders.Add("Origin", "http://localhost");
		return client;
	}

	internal async Task<HttpClient> LoginAsync(string role, string? username = null) {
		CreateAccount(role, username);
		HttpClient client = Client();
		using HttpResponseMessage response = await client.PostAsJsonAsync("/api/auth/login", new { Username = username ?? role, Password = "test password" });
		response.EnsureSuccessStatusCode();
		return client;
	}

	public override async ValueTask DisposeAsync() {
		await base.DisposeAsync();
		if (Directory.Exists(State)) {
			Directory.Delete(State, true);
		}
	}
}
