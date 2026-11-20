using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Mio.Core.Domain;

namespace Mio.Core.Storage;

/// <summary>账号、人物与通道绑定仓储，负责创建账号、PBKDF2 密码校验、会话兜底及绑定撤销。</summary>
public sealed class IdentityRepository(Database db) {
	public const string PROFILE = "SELECT a.account_id,a.username,a.role,a.person_id,p.display_name,p.preferred_name FROM accounts a LEFT JOIN persons p ON p.person_id=a.person_id";

	/// <summary>创建新账号（可选同时建立关联人物和默认私聊会话）。</summary>
	public JsonObject Create(JsonObject input, bool initialize = false) {
		string username = input.Required("username");
		string password = input.Required("password");
		string role = input.Required("role");
		return db.Write(session => {
			if (initialize && session.Count("SELECT count(*) FROM accounts WHERE role=$p0", role) > 0) {
				throw DomainError.Conflict("角色已初始化");
			}
			bool root_with_person = role == "root" && (input.Optional("person_id") is not null || input.Flag("with_person") == true || !string.IsNullOrWhiteSpace(input.Optional("display_name")));
			string? person_id = role == "root" && !root_with_person ? null : input.Optional("person_id") ?? CreatePerson(session, input.Optional("display_name") ?? username, input.Optional("preferred_name"));
			string id = Database.Id();
			byte[] salt = RandomNumberGenerator.GetBytes(16);
			session.Execute("INSERT INTO accounts(account_id,username,password_hash,password_salt,role,person_id,created_at,updated_at) VALUES($p0,$p1,$p2,$p3,$p4,$p5,$p6,$p6)", id, username, Hash(password, salt), salt, role, person_id, db.Now);
			EnsureConversation(session, role, person_id);
			return session.One(PROFILE + " WHERE a.account_id=$p0", id)!;
		});
	}

	internal string CreatePerson(SqlSession session, string name, string? preferred) {
		string person_id = Database.Id();
		session.Execute("INSERT INTO persons(person_id,display_name,preferred_name,created_at,updated_at) VALUES($p0,$p1,$p2,$p3,$p3)", person_id, name, preferred, db.Now);
		return person_id;
	}

	internal void EnsureConversation(SqlSession session, string role, string? person_id) {
		if (person_id is null) {
			return;
		}
		bool owner = role == "owner";
		string suffix = owner ? "owner" : "person:" + person_id;
		session.Execute("INSERT INTO conversations(conversation_id,kind,isolation_scope_id,title,channel_type,owner_person_id,created_at,updated_at) VALUES($p0,$p1,$p2,'御坂澪',$p3,$p4,$p5,$p5) ON CONFLICT(conversation_id) DO UPDATE SET owner_person_id=excluded.owner_person_id WHERE conversations.owner_person_id IS NULL",
			"conv:" + suffix, owner ? "owner_unified" : "private", "scope:" + suffix, owner ? "unified" : "web", person_id, db.Now);
	}

	private static byte[] Hash(string password, byte[] salt) {
		return Rfc2898DeriveBytes.Pbkdf2(password, salt, 210000, HashAlgorithmName.SHA256, 32);
	}

	/// <summary>校验用户名和密码（恒定时间比对 PBKDF2 哈希），失败或已禁用返回 null。</summary>
	public Account? Authenticate(string username, string password) {
		using SqlSession session = db.Open();
		Account? account = session.One("SELECT * FROM accounts WHERE username=$p0 AND disabled=0", username)?.Deserialize<Account>(Database.Json);
		return account is not null && CryptographicOperations.FixedTimeEquals(account.PasswordHash, Hash(password, account.PasswordSalt)) ? account : null;
	}

	/// <summary>修改账号角色、密码或禁用状态，并递增 session_epoch 立即踢出旧登录态。</summary>
	public JsonObject PatchAccount(string id, JsonObject input) {
		return db.Write(session => {
			Account account = session.One("SELECT * FROM accounts WHERE account_id=$p0", id)?.Deserialize<Account>(Database.Json) ?? throw DomainError.Missing();
			string role = input.Optional("role") ?? account.Role;
			string? person = role == "root" ? account.PersonId : account.PersonId ?? CreatePerson(session, account.Username, null);
			string? password = input.Optional("password");
			byte[] salt = password is null ? account.PasswordSalt : RandomNumberGenerator.GetBytes(16);
			session.Execute("UPDATE accounts SET role=$p1,person_id=$p2,password_hash=$p3,password_salt=$p4,disabled=$p5,updated_at=$p6,session_epoch=session_epoch+1 WHERE account_id=$p0",
				id, role, person, password is null ? account.PasswordHash : Hash(password, salt), salt, input.Flag("disabled") ?? account.Disabled, db.Now);
			EnsureConversation(session, role, person);
			return session.One(PROFILE + " WHERE a.account_id=$p0", id)!;
		});
	}

	public JsonObject Bind(JsonObject input) {
		return db.Write(session => {
			string id = Database.Id();
			session.Execute("INSERT INTO channel_bindings(binding_id,person_id,channel_type,channel_instance_id,external_user_id,created_at) VALUES($p0,$p1,$p2,$p3,$p4,$p5)",
				id, input.Required("person_id"), input.Required("channel_type"), input.Optional("channel_instance_id") ?? "default", input.Required("external_user_id"), db.Now);
			return session.One("SELECT * FROM channel_bindings WHERE binding_id=$p0", id)!;
		});
	}

	public void Revoke(string id) {
		using SqlSession session = db.Open();
		if (session.Execute("UPDATE channel_bindings SET active=0,revoked_at=COALESCE(revoked_at,$p1) WHERE binding_id=$p0", id, db.Now) == 0) {
			throw DomainError.Missing();
		}
	}
}
