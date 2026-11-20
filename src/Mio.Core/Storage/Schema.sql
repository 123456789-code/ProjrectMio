CREATE TABLE IF NOT EXISTS persons (
	person_id TEXT PRIMARY KEY NOT NULL,
	display_name TEXT NOT NULL,
	preferred_name TEXT,
	notes TEXT NOT NULL DEFAULT '',
	preferred_channel TEXT NOT NULL DEFAULT 'web',
	sync_proactive_channels_json TEXT NOT NULL DEFAULT '[]',
	daily_quota_override INTEGER,
	use_shared_pool INTEGER,
	created_at TEXT NOT NULL,
	updated_at TEXT NOT NULL
);

CREATE TABLE IF NOT EXISTS accounts (
	account_id TEXT PRIMARY KEY NOT NULL,
	username TEXT NOT NULL UNIQUE,
	password_hash BLOB NOT NULL,
	password_salt BLOB NOT NULL,
	role TEXT NOT NULL CHECK (role IN ('superadmin','root','owner','trusted','guest')),
	person_id TEXT REFERENCES persons(person_id) CHECK ((role='root')=(person_id IS NULL)),
	session_epoch INTEGER NOT NULL DEFAULT 1,
	disabled INTEGER NOT NULL DEFAULT 0,
	created_at TEXT NOT NULL,
	updated_at TEXT NOT NULL
);

CREATE TABLE IF NOT EXISTS channel_bindings (
	binding_id TEXT PRIMARY KEY NOT NULL,
	person_id TEXT NOT NULL REFERENCES persons(person_id),
	channel_type TEXT NOT NULL,
	channel_instance_id TEXT NOT NULL DEFAULT 'default',
	external_user_id TEXT NOT NULL,
	verified INTEGER NOT NULL DEFAULT 1,
	active INTEGER NOT NULL DEFAULT 1,
	created_at TEXT NOT NULL,
	revoked_at TEXT
);

CREATE TABLE IF NOT EXISTS conversations (
	conversation_id TEXT PRIMARY KEY NOT NULL,
	kind TEXT NOT NULL CHECK (kind IN ('owner_unified','private','group')),
	isolation_scope_id TEXT NOT NULL,
	title TEXT NOT NULL,
	channel_type TEXT,
	external_conversation_id TEXT,
	owner_person_id TEXT REFERENCES persons(person_id),
	group_manager_person_id TEXT REFERENCES persons(person_id),
	quota_policy_json TEXT,
	last_message_at TEXT,
	created_at TEXT NOT NULL,
	updated_at TEXT NOT NULL
);

CREATE TABLE IF NOT EXISTS messages (
	message_id TEXT PRIMARY KEY NOT NULL,
	conversation_id TEXT NOT NULL REFERENCES conversations(conversation_id),
	isolation_scope_id TEXT NOT NULL,
	client_msg_id TEXT,
	platform_event_id TEXT,
	sender_kind TEXT NOT NULL CHECK (sender_kind IN ('person','mio','system')),
	sender_person_id TEXT REFERENCES persons(person_id),
	sender_external_id TEXT,
	sender_display_name TEXT NOT NULL,
	source_channel TEXT NOT NULL,
	content_text TEXT NOT NULL DEFAULT '',
	attachments_json TEXT NOT NULL DEFAULT '[]',
	reply_to_message_id TEXT,
	trace_id TEXT,
	consolidated INTEGER NOT NULL DEFAULT 0,
	status TEXT NOT NULL DEFAULT 'sent',
	created_at TEXT NOT NULL
);

CREATE TABLE IF NOT EXISTS deliveries (
	delivery_id TEXT PRIMARY KEY NOT NULL,
	message_id TEXT NOT NULL REFERENCES messages(message_id),
	conversation_id TEXT NOT NULL,
	recipient_person_id TEXT,
	channel_type TEXT NOT NULL,
	channel_instance_id TEXT NOT NULL DEFAULT 'default',
	target_address TEXT NOT NULL,
	status TEXT NOT NULL CHECK (status IN ('queued','accepted','delivered','failed','uncertain')),
	platform_message_id TEXT,
	meaning TEXT,
	error_message TEXT,
	attempt_count INTEGER NOT NULL DEFAULT 0,
	next_retry_at TEXT,
	created_at TEXT NOT NULL,
	updated_at TEXT NOT NULL
);

CREATE TABLE IF NOT EXISTS attachments (
	attachment_id TEXT PRIMARY KEY NOT NULL,
	message_id TEXT REFERENCES messages(message_id),
	conversation_id TEXT NOT NULL,
	kind TEXT NOT NULL CHECK (kind IN ('image','file','audio')),
	original_name TEXT NOT NULL,
	mime_type TEXT NOT NULL,
	size_bytes INTEGER NOT NULL,
	sha256 TEXT NOT NULL,
	storage_path TEXT,
	summary_text TEXT NOT NULL DEFAULT '',
	retention_policy TEXT NOT NULL DEFAULT 'keep',
	deleted_blob_at TEXT,
	created_at TEXT NOT NULL
);

CREATE TABLE IF NOT EXISTS persona_versions (
	version INTEGER PRIMARY KEY AUTOINCREMENT,
	body TEXT NOT NULL,
	editor_kind TEXT NOT NULL CHECK (editor_kind IN ('superadmin','root','owner','mio','migration')),
	editor_account_id TEXT REFERENCES accounts(account_id),
	editor_username TEXT,
	reason TEXT NOT NULL,
	parent_version INTEGER,
	created_at TEXT NOT NULL
);

CREATE TABLE IF NOT EXISTS memory_episodes (
	episode_id TEXT PRIMARY KEY NOT NULL,
	audience_scope TEXT NOT NULL,
	participant_person_ids_json TEXT NOT NULL DEFAULT '[]',
	title TEXT NOT NULL,
	vivid_text TEXT NOT NULL,
	hazy_text TEXT NOT NULL,
	faint_text TEXT NOT NULL,
	importance REAL NOT NULL CHECK (importance BETWEEN 0.1 AND 1),
	base_clarity REAL NOT NULL DEFAULT 1 CHECK (base_clarity BETWEEN 0 AND 1),
	half_life_days REAL NOT NULL,
	reinforce_count INTEGER NOT NULL DEFAULT 0,
	pinned INTEGER NOT NULL DEFAULT 0,
	disabled INTEGER NOT NULL DEFAULT 0,
	source_message_ids_json TEXT NOT NULL DEFAULT '[]',
	keywords TEXT NOT NULL DEFAULT '',
	occurred_at TEXT NOT NULL,
	last_reinforced_at TEXT NOT NULL,
	created_at TEXT NOT NULL,
	updated_at TEXT NOT NULL
);

CREATE TABLE IF NOT EXISTS memory_facts (
	fact_id TEXT PRIMARY KEY NOT NULL,
	audience_scope TEXT NOT NULL,
	subject_person_id TEXT,
	category TEXT NOT NULL CHECK (category IN ('preference','commitment','fact','relationship','correction')),
	subject TEXT NOT NULL,
	body TEXT NOT NULL,
	state TEXT NOT NULL CHECK (state IN ('active','superseded','disabled')),
	version INTEGER NOT NULL DEFAULT 1,
	supersedes_fact_id TEXT,
	source_message_ids_json TEXT NOT NULL DEFAULT '[]',
	valid_from TEXT NOT NULL,
	valid_until TEXT,
	created_at TEXT NOT NULL,
	updated_at TEXT NOT NULL
);

CREATE TABLE IF NOT EXISTS thought_notes (
	note_id TEXT PRIMARY KEY NOT NULL,
	isolation_scope_id TEXT NOT NULL,
	body TEXT NOT NULL,
	updated_at TEXT NOT NULL,
	expires_at TEXT
);

CREATE TABLE IF NOT EXISTS poi_items (
	poi_id TEXT PRIMARY KEY NOT NULL,
	title TEXT NOT NULL,
	description TEXT NOT NULL DEFAULT '',
	status TEXT NOT NULL CHECK (status IN ('active','paused','done','archived')),
	priority INTEGER NOT NULL DEFAULT 50,
	notes TEXT NOT NULL DEFAULT '',
	last_touched_at TEXT NOT NULL,
	created_at TEXT NOT NULL,
	updated_at TEXT NOT NULL
);

CREATE TABLE IF NOT EXISTS reminders (
	reminder_id TEXT PRIMARY KEY NOT NULL,
	purpose TEXT NOT NULL CHECK (purpose IN ('reminder','personal_wake')),
	creator_person_id TEXT,
	target_person_id TEXT,
	target_conversation_id TEXT,
	topic TEXT NOT NULL,
	due_at TEXT NOT NULL,
	status TEXT NOT NULL CHECK (status IN ('pending','fired','cancelled')),
	created_at TEXT NOT NULL,
	fired_at TEXT
);

CREATE TABLE IF NOT EXISTS initiative_events (
	event_id TEXT PRIMARY KEY NOT NULL,
	trigger_kind TEXT NOT NULL,
	triggered_at TEXT NOT NULL,
	decision_summary TEXT NOT NULL,
	action_taken TEXT NOT NULL,
	skip_reason TEXT,
	target_person_id TEXT,
	delivery_ids_json TEXT NOT NULL DEFAULT '[]',
	trace_id TEXT
);

CREATE TABLE IF NOT EXISTS turn_traces (
	trace_id TEXT PRIMARY KEY NOT NULL,
	conversation_id TEXT,
	isolation_scope_id TEXT NOT NULL,
	trigger_kind TEXT NOT NULL,
	started_at TEXT NOT NULL,
	completed_at TEXT,
	engine_name TEXT NOT NULL,
	session_id TEXT,
	model_input_json TEXT NOT NULL,
	injected_memories_json TEXT NOT NULL,
	mounted_tools_json TEXT NOT NULL,
	tool_calls_json TEXT NOT NULL DEFAULT '[]',
	output_messages_json TEXT NOT NULL DEFAULT '[]',
	stop_reason TEXT,
	error_message TEXT
);

CREATE TABLE IF NOT EXISTS auto_approval_windows (
	window_id TEXT PRIMARY KEY NOT NULL,
	created_by_account_id TEXT NOT NULL REFERENCES accounts(account_id),
	scope TEXT NOT NULL CHECK (scope IN ('territory_external_readonly','all_tools')),
	reason TEXT NOT NULL,
	starts_at TEXT NOT NULL,
	expires_at TEXT NOT NULL,
	revoked_at TEXT
);

CREATE TABLE IF NOT EXISTS approvals (
	approval_id TEXT PRIMARY KEY NOT NULL,
	trace_id TEXT,
	tool_name TEXT NOT NULL,
	arguments_json TEXT NOT NULL,
	reason TEXT NOT NULL,
	scope_summary TEXT NOT NULL,
	status TEXT NOT NULL CHECK (status IN ('pending','approved','denied','auto_approved','expired')),
	resolved_by_account_id TEXT REFERENCES accounts(account_id),
	auto_window_id TEXT REFERENCES auto_approval_windows(window_id),
	created_at TEXT NOT NULL,
	expires_at TEXT NOT NULL,
	resolved_at TEXT
);

CREATE TABLE IF NOT EXISTS usage_records (
	record_id INTEGER PRIMARY KEY AUTOINCREMENT,
	day_key TEXT NOT NULL,
	category TEXT NOT NULL CHECK (category IN ('chat','memory_consolidation','initiative','reminder')),
	person_id TEXT,
	conversation_id TEXT,
	role_at_call TEXT,
	counted_in_shared_pool INTEGER NOT NULL DEFAULT 0,
	created_at TEXT NOT NULL
);

CREATE TABLE IF NOT EXISTS kv_config (
	key TEXT PRIMARY KEY NOT NULL,
	value_json TEXT NOT NULL,
	updated_at TEXT NOT NULL
);

CREATE TABLE IF NOT EXISTS audit_logs (
	audit_id TEXT PRIMARY KEY NOT NULL,
	actor_kind TEXT NOT NULL CHECK (actor_kind IN ('account','mio','system')),
	actor_account_id TEXT REFERENCES accounts(account_id),
	actor_username TEXT NOT NULL,
	actor_role TEXT NOT NULL,
	action TEXT NOT NULL,
	target_type TEXT NOT NULL,
	target_id TEXT,
	summary TEXT NOT NULL,
	detail_json TEXT NOT NULL DEFAULT '{}',
	created_at TEXT NOT NULL
);

CREATE INDEX IF NOT EXISTS audit_timeline ON audit_logs(created_at DESC);
CREATE INDEX IF NOT EXISTS audit_by_actor ON audit_logs(actor_username,created_at DESC);

CREATE UNIQUE INDEX IF NOT EXISTS active_binding ON channel_bindings(channel_type,channel_instance_id,external_user_id) WHERE active=1;
CREATE UNIQUE INDEX IF NOT EXISTS client_message ON messages(conversation_id,client_msg_id) WHERE client_msg_id IS NOT NULL;
CREATE UNIQUE INDEX IF NOT EXISTS platform_event ON messages(source_channel,platform_event_id) WHERE platform_event_id IS NOT NULL;
CREATE INDEX IF NOT EXISTS message_history ON messages(conversation_id,created_at,message_id);
CREATE INDEX IF NOT EXISTS daily_usage ON usage_records(day_key,category,person_id);
CREATE VIRTUAL TABLE IF NOT EXISTS messages_fts USING fts5(content_text,sender_display_name,content='messages',content_rowid='rowid');
CREATE TRIGGER IF NOT EXISTS message_insert AFTER INSERT ON messages BEGIN
	INSERT INTO messages_fts(rowid,content_text,sender_display_name) VALUES(new.rowid,new.content_text,new.sender_display_name);
END;
CREATE TRIGGER IF NOT EXISTS message_delete AFTER DELETE ON messages BEGIN
	INSERT INTO messages_fts(messages_fts,rowid,content_text,sender_display_name) VALUES('delete',old.rowid,old.content_text,old.sender_display_name);
END;
CREATE TRIGGER IF NOT EXISTS message_update AFTER UPDATE OF content_text,sender_display_name ON messages BEGIN
	INSERT INTO messages_fts(messages_fts,rowid,content_text,sender_display_name) VALUES('delete',old.rowid,old.content_text,old.sender_display_name);
	INSERT INTO messages_fts(rowid,content_text,sender_display_name) VALUES(new.rowid,new.content_text,new.sender_display_name);
END;
PRAGMA user_version=2;
