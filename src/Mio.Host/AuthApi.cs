using System.Collections.Concurrent;
using System.Security.Claims;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Mio.Core.Domain;
using Mio.Core.Security;
using Mio.Core.Storage;

namespace Mio.Host;

/// <summary>登录失败限流器：按远程 IP 限制 5 分钟窗口内的连续失败次数，防公网暴力破解与 PBKDF2 DoS。</summary>
internal sealed class LoginRateLimiter(TimeProvider clock) {
	private const int MAX_FAILURES = 10;
	private static readonly TimeSpan Window = TimeSpan.FromMinutes(5);
	private readonly ConcurrentDictionary<string, Queue<DateTimeOffset>> Failures = new();

	public void EnsureAllowed(string key) {
		DateTimeOffset now = clock.GetUtcNow();
		if (!Failures.TryGetValue(key, out Queue<DateTimeOffset>? queue)) {
			return;
		}
		lock (queue) {
			Prune(queue, now);
			if (queue.Count >= MAX_FAILURES) {
				throw new DomainError(429, "TOO_MANY_REQUESTS", "登录失败次数过多，请稍后再试");
			}
		}
	}

	public void RecordFailure(string key) {
		DateTimeOffset now = clock.GetUtcNow();
		Queue<DateTimeOffset> queue = Failures.GetOrAdd(key, _ => new());
		lock (queue) {
			Prune(queue, now);
			queue.Enqueue(now);
		}
	}

	public void Reset(string key) {
		Failures.TryRemove(key, out _);
	}

	private static void Prune(Queue<DateTimeOffset> queue, DateTimeOffset now) {
		DateTimeOffset cutoff = now - Window;
		while (queue.Count > 0 && queue.Peek() <= cutoff) {
			queue.Dequeue();
		}
	}
}

/// <summary>认证与路由总装配端点，负责登录、托盘一次性票据兑换以及受保护 API 分组挂载。</summary>
internal static class AuthApi {
	/// <summary>注册无需登录的认证入口（初始化状态检查、密码登录、托盘票据签发与兑换）。</summary>
	public static void MapPublic(WebApplication app) {
		app.MapGet("/api/auth/bootstrap-status", (Database db, IConfiguration config) => {
			using SqlSession session = db.Open();
			return new { HasRoot = session.Count("SELECT count(*) FROM accounts WHERE role='root'") > 0, HasOwner = session.Count("SELECT count(*) FROM accounts WHERE role='owner'") > 0, PublicMode = config.GetSection("PublicOrigins").GetChildren().Any() };
		});
		app.MapPost("/api/auth/login", async (HttpContext ctx, JsonObject body, IdentityRepository identities, Database db, AuditService audit, LoginRateLimiter limiter) => {
			string client_key = ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown";
			limiter.EnsureAllowed(client_key);
			Account? account = identities.Authenticate(body.Required("username"), body.Required("password"));
			if (account is null) {
				limiter.RecordFailure(client_key);
				throw new DomainError(401, "INVALID_CREDENTIALS", "用户名或密码错误");
			}
			limiter.Reset(client_key);
			await SignIn(ctx, account);
			audit.RecordAccount(account.AccountId, account.Username, account.Role, "auth.login", "auth", account.AccountId, $"账号 {account.Username} 通过密码登录");
			using SqlSession session = db.Open();
			return session.One(IdentityRepository.PROFILE + " WHERE a.account_id=$p0", account.AccountId);
		});
		app.MapPost("/api/auth/tray-ticket", (HttpContext ctx, TrayTickets tickets) => {
			string ticket = tickets.Issue(ctx.Request.Headers["X-Mio-Tray-Secret"].ToString());
			int port = ctx.Connection.LocalPort;
			return new { LoginUrl = $"{ctx.Request.Scheme}://127.0.0.1:{port}/api/auth/ticket/{ticket}" };
		});
		app.MapGet("/api/auth/ticket/{ticket}", async (HttpContext ctx, TrayTickets tickets, AuditService audit, string ticket) => {
			Account account = tickets.Redeem(ticket);
			await SignIn(ctx, account);
			audit.RecordAccount(account.AccountId, account.Username, account.Role, "auth.tray_login", "auth", account.AccountId, $"账号 {account.Username} 通过本机托盘一次性票据登录");
			return Results.Redirect("/");
		});
	}

	private static Task SignIn(HttpContext ctx, Account account) {
		List<Claim> claims = [new(ClaimTypes.NameIdentifier, account.AccountId), new(ClaimTypes.Name, account.Username), new(ClaimTypes.Role, account.Role), new("session_epoch", account.SessionEpoch.ToString())];
		if (account.PersonId is not null) {
			claims.Add(new("person_id", account.PersonId));
		}
		return ctx.SignInAsync(new ClaimsPrincipal(new ClaimsIdentity(claims, CookieAuthenticationDefaults.AuthenticationScheme)));
	}

	/// <summary>注册登录后的核心业务路由，按角色划分为普通会话、管理员观测与 root 系统管理。</summary>
	public static void MapAuthenticated(this RouteGroupBuilder api) {
		api.MapPost("/auth/logout", async (HttpContext ctx, AuditService audit) => {
			audit.RecordAccount(ctx.AccountId(), ctx.Username(), ctx.Role(), "auth.logout", "auth", ctx.AccountId(), $"账号 {ctx.Username()} 退出登录");
			await ctx.SignOutAsync();
			return Results.NoContent();
		});
		api.MapGet("/auth/me", (HttpContext ctx, Database db, ApprovalService approvals) => {
			using SqlSession session = db.Open();
			JsonObject me = session.One(IdentityRepository.PROFILE + " WHERE a.account_id=$p0", ctx.AccountId())!;
			bool admin = ctx.Role() is "root" or "owner";
			me["unread_approvals"] = admin ? session.Count("SELECT count(*) FROM approvals WHERE status='pending' AND expires_at>$p0", db.Now) : 0;
			me["active_auto_approval"] = admin ? approvals.Active()?.SelectFields("window_id", "scope", "expires_at") : null;
			return me;
		});
		api.MapGet("/ws", async (HttpContext ctx, SocketHub hub) => await hub.ConnectAsync(ctx));
		ChatApi.Map(api);
		RouteGroupBuilder admin = api.Roles("owner", "root");
		ManagementApi.Map(api.Roles("root"));
		Observatory.Map(admin);
		ControlApi.Map(admin, api.Roles("root", "owner", "trusted"));
	}
}
