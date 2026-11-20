using System.Text.Json.Nodes;
using Mio.Core.Domain;
using Mio.Core.Storage;

namespace Mio.Core.Security;

/// <summary>工具权限审批服务，管理人工审批队列、超时过期以及管理员的限时自动批准窗口。</summary>
public sealed class ApprovalService(Database db) {
	public event Action<string, object>? Changed;

	private static void Admin(SqlSession session, string account_id) {
		if (session.Count("SELECT count(*) FROM accounts WHERE account_id=$p0 AND role IN ('owner','root') AND disabled=0", account_id) == 0) {
			throw DomainError.Forbidden();
		}
	}

	private JsonObject? Active(SqlSession session) {
		return session.One("SELECT * FROM auto_approval_windows WHERE starts_at<=$p0 AND expires_at>$p0 AND revoked_at IS NULL ORDER BY rowid DESC LIMIT 1", db.Now);
	}

	public JsonObject? Active() {
		using SqlSession session = db.Open();
		return Active(session);
	}

	public JsonObject OpenWindow(string account_id, int minutes, string scope, string reason) {
		if (minutes is < 1 or > 720 || scope is not ("territory_external_readonly" or "all_tools")) {
			throw DomainError.Invalid("自动批准范围或时长无效");
		}
		JsonObject window = db.Write(session => {
			Admin(session, account_id);
			string id = Database.Id();
			string now = db.Now;
			session.Execute("UPDATE auto_approval_windows SET revoked_at=$p0 WHERE revoked_at IS NULL AND expires_at>$p0", now);
			session.Execute("INSERT INTO auto_approval_windows(window_id,created_by_account_id,scope,reason,starts_at,expires_at) VALUES($p0,$p1,$p2,$p3,$p4,$p5)", id, account_id, scope, reason, now, Database.Format(db.Clock.GetUtcNow().AddMinutes(minutes)));
			return session.One("SELECT * FROM auto_approval_windows WHERE window_id=$p0", id)!;
		});
		Changed?.Invoke("auto_approval.updated", new { ActiveWindow = window });
		return window;
	}

	public void Revoke(string account_id) {
		db.Write(session => {
			Admin(session, account_id);
			return session.Execute("UPDATE auto_approval_windows SET revoked_at=$p0 WHERE revoked_at IS NULL AND expires_at>$p0", db.Now);
		});
		Changed?.Invoke("auto_approval.updated", new { ActiveWindow = (object?)null });
	}

	/// <summary>发起一条权限审批请求；若当前命中有效的自动批准窗口则直接自动放行。</summary>
	public JsonObject Request(string? trace_id, string tool_name, JsonObject arguments, string reason, string scope_summary, bool external_readonly, DateTimeOffset expires_at) {
		JsonObject approval = db.Write(session => {
			JsonObject? window = Active(session);
			bool expired = expires_at <= db.Clock.GetUtcNow();
			bool automatic = !expired && window is not null && (window.Required("scope") == "all_tools" || external_readonly);
			string id = Database.Id();
			session.Execute("INSERT INTO approvals VALUES($p0,$p1,$p2,$p3,$p4,$p5,$p6,NULL,$p7,$p8,$p9,$p10)", id, trace_id, tool_name, arguments, reason, scope_summary, expired ? "expired" : automatic ? "auto_approved" : "pending", automatic ? window!["window_id"] : null, db.Now, Database.Format(expires_at), automatic || expired ? db.Now : null);
			return session.One("SELECT * FROM approvals WHERE approval_id=$p0", id)!;
		});
		Changed?.Invoke(approval.Required("status") == "pending" ? "approval.requested" : "approval.resolved", approval);
		return approval;
	}

	/// <summary>阻塞等待指定审批单被管理员处理或超时，返回是否允许执行。</summary>
	public async Task<bool> WaitForResolutionAsync(string approval_id, CancellationToken token) {
		var resolved = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		void OnChanged(string name, object data) {
			if (name == "approval.resolved" && data is JsonObject row && row.Optional("approval_id") == approval_id) {
				resolved.TrySetResult();
			}
		}
		Changed += OnChanged;
		try {
			using SqlSession session = db.Open();
			JsonObject row = session.One("SELECT status,expires_at FROM approvals WHERE approval_id=$p0", approval_id) ?? throw DomainError.Missing();
			if (row.Required("status") == "pending") {
				TimeSpan remaining = DateTimeOffset.Parse(row.Required("expires_at")) - db.Clock.GetUtcNow();
				if (remaining > TimeSpan.Zero) {
					try {
						await resolved.Task.WaitAsync(remaining, db.Clock, token);
					}
					catch (TimeoutException) { }
				}
				Expire();
				row = session.One("SELECT status FROM approvals WHERE approval_id=$p0", approval_id)!;
			}
			return row.Required("status") is "approved" or "auto_approved";
		}
		catch (OperationCanceledException) when (token.IsCancellationRequested) {
			using SqlSession session = db.Open();
			JsonObject? expired = session.One("UPDATE approvals SET status='expired',resolved_at=$p1 WHERE approval_id=$p0 AND status='pending' RETURNING approval_id,status,resolved_at", approval_id, db.Now);
			if (expired is not null) {
				Changed?.Invoke("approval.resolved", expired);
			}
			throw;
		}
		finally {
			Changed -= OnChanged;
		}
	}

	public void Expire() {
		using SqlSession session = db.Open();
		foreach (JsonObject row in session.Rows("UPDATE approvals SET status='expired',resolved_at=$p0 WHERE status='pending' AND expires_at<=$p0 RETURNING approval_id,status,resolved_at", db.Now)) {
			Changed?.Invoke("approval.resolved", row);
		}
	}

	public JsonObject Resolve(string account_id, string id, string decision) {
		string status = decision switch { "approve" => "approved", "deny" => "denied", _ => throw DomainError.Invalid("审批决定无效") };
		Expire();
		JsonObject row = db.Write(session => {
			Admin(session, account_id);
			if (session.Execute("UPDATE approvals SET status=$p1,resolved_by_account_id=$p2,resolved_at=$p3 WHERE approval_id=$p0 AND status='pending' AND expires_at>$p3", id, status, account_id, db.Now) == 0) {
				throw session.Count("SELECT count(*) FROM approvals WHERE approval_id=$p0", id) == 0 ? DomainError.Missing() : DomainError.Conflict("请求已处理或过期");
			}
			return session.One("SELECT * FROM approvals WHERE approval_id=$p0", id)!;
		});
		Changed?.Invoke("approval.resolved", row.SelectFields("approval_id", "status", "resolved_at"));
		return row;
	}
}
