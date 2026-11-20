using System.Security.Claims;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Mio.Core.Domain;
using Mio.Core.Security;
using Mio.Core.Storage;

namespace Mio.Host;

internal static class AuthApi {
	public static void MapPublic(WebApplication app) {
		app.MapGet("/api/auth/bootstrap-status", (Database db, IConfiguration config) => {
			using SqlSession session = db.Open();
			return new { HasRoot = session.Count("SELECT count(*) FROM accounts WHERE role='root'") > 0, HasOwner = session.Count("SELECT count(*) FROM accounts WHERE role='owner'") > 0, PublicMode = config.GetSection("PublicOrigins").GetChildren().Any() };
		});
		app.MapPost("/api/auth/login", async (HttpContext ctx, JsonObject body, IdentityRepository identities, Database db, AuditService audit) => {
			Account account = identities.Authenticate(body.Required("username"), body.Required("password")) ?? throw new DomainError(401, "INVALID_CREDENTIALS", "用户名或密码错误");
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

	public static void MapAuthenticated(this RouteGroupBuilder api) {
		api.MapPost("/auth/logout", async (HttpContext ctx, Database db, AuditService audit) => {
			audit.RecordAccount(ctx.AccountId(), ctx.Username(db), ctx.Role(), "auth.logout", "auth", ctx.AccountId(), $"账号 {ctx.Username(db)} 退出登录");
			await ctx.SignOutAsync();
			return Results.NoContent();
		});
		api.MapGet("/auth/me", (HttpContext ctx, Database db, ApprovalService approvals) => {
			using SqlSession session = db.Open();
			JsonObject me = session.One(IdentityRepository.PROFILE + " WHERE a.account_id=$p0", ctx.AccountId())!;
			bool admin = ctx.Role() is "superadmin" or "root" or "owner";
			me["unread_approvals"] = admin ? session.Count("SELECT count(*) FROM approvals WHERE status='pending' AND expires_at>$p0", db.Now) : 0;
			me["active_auto_approval"] = admin ? approvals.Active()?.SelectFields("window_id", "scope", "expires_at") : null;
			return me;
		});
		api.MapGet("/ws", async (HttpContext ctx, SocketHub hub) => await hub.ConnectAsync(ctx));
		ChatApi.Map(api);
		RouteGroupBuilder admin = api.Roles("superadmin", "owner", "root");
		ManagementApi.Map(api.Roles("superadmin", "root"));
		Observatory.Map(admin, api.Roles("superadmin", "owner"));
		ControlApi.Map(admin, api.Roles("superadmin", "root", "owner", "trusted"));
	}
}
