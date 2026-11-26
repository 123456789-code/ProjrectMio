using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Security.Claims;
using System.Text.Json;
using System.Threading.Channels;
using Mio.Core.Chat;
using Mio.Core.Domain;
using Mio.Core.Security;
using Mio.Core.Storage;

namespace Mio.Host;

/// <summary>WebSocket 实时事件中心（/api/ws），按用户权限过滤并推送消息流、状态与审批事件。</summary>
internal sealed class SocketHub(Database db, ApprovalService approvals, IHostApplicationLifetime lifetime) : IRealtimeSink {
	private const int MAX_FRAME_BYTES = 64 * 1024;
	private const int MAX_QUEUED_EVENTS = 256;

	/// <summary>单个已连接 WebSocket 客户端的身份与待发送消息队列。</summary>
	private sealed class Peer(ClaimsPrincipal user) {
		public ClaimsPrincipal User { get; } = user;
		public Channel<byte[]> Queue { get; } = Channel.CreateBounded<byte[]>(new BoundedChannelOptions(MAX_QUEUED_EVENTS) { SingleReader = true, FullMode = BoundedChannelFullMode.DropOldest });
	}

	private readonly ConcurrentDictionary<Peer, byte> Peers = new();

	public void Start() {
		approvals.Changed += AdminEvent;
	}

	public void Stop() {
		approvals.Changed -= AdminEvent;
	}

	public void AdminEvent(string name, object data) {
		Publish(name, data, user => user.IsInRole("owner") || user.IsInRole("root"));
	}

	private byte[] Encode(string name, object data) {
		return JsonSerializer.SerializeToUtf8Bytes(new { Event = name, Timestamp = db.Now, Data = data }, Database.Json);
	}

	public void Publish(string name, object data, Func<ClaimsPrincipal, bool> visible) {
		byte[] bytes = Encode(name, data);
		foreach (Peer peer in Peers.Keys.Where(peer => visible(peer.User))) {
			peer.Queue.Writer.TryWrite(bytes);
		}
	}

	/// <summary>向所有有权查看指定会话的在线客户端推送事件。</summary>
	public void ConversationEvent(string name, string conversation_id, object data) {
		using SqlSession session = db.Open();
		Publish(name, data, user => ChatRepository.CanRead(session, user.FindFirstValue(ClaimTypes.Role)!, user.FindFirstValue("person_id"), conversation_id));
	}

	/// <summary>升级 WebSocket 连接，发送 hello 握手并并发维持读写循环。</summary>
	public async Task ConnectAsync(HttpContext context) {
		if (!context.WebSockets.IsWebSocketRequest) {
			throw DomainError.Invalid("需要 WebSocket 连接");
		}
		using WebSocket socket = await context.WebSockets.AcceptWebSocketAsync();
		using var cancel = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted, lifetime.ApplicationStopping);
		var peer = new Peer(context.User);
		string server_version = typeof(Program).Assembly.GetName().Version?.ToString(3) ?? "1.0.0";
		using (SqlSession session = db.Open()) {
			peer.Queue.Writer.TryWrite(Encode("hello", new { ServerVersion = server_version, Role = context.Role(), UnreadApprovals = RolePolicy.IsAdmin(context.Role()) ? session.Count("SELECT count(*) FROM approvals WHERE status='pending' AND expires_at>$p0", db.Now) : 0 }));
		}
		Peers.TryAdd(peer, 0);
		Task writer = WriteAsync(peer, socket, cancel.Token);
		Task reader = ReadAsync(peer, socket, cancel.Token);
		try {
			await Task.WhenAny(writer, reader);
			await cancel.CancelAsync();
			await Task.WhenAll(reader, writer);
		}
		catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
		catch (WebSocketException) when (socket.State != WebSocketState.Open) { }
		finally {
			Peers.TryRemove(peer, out _);
			peer.Queue.Writer.TryComplete();
			if (socket.State is WebSocketState.CloseReceived or WebSocketState.Open) {
				using var close_timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
				try {
					await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, close_timeout.Token);
				}
				catch {
					// Ignore close handshake timeout or abrupt disconnect on teardown.
				}
			}
		}
	}

	private async Task WriteAsync(Peer peer, WebSocket socket, CancellationToken token) {
		await foreach (byte[] bytes in peer.Queue.Reader.ReadAllAsync(token)) {
			if (!Access.Current(db, peer.User)) {
				return;
			}
			await socket.SendAsync(bytes.AsMemory(), WebSocketMessageType.Text, true, token);
		}
	}

	private async Task ReadAsync(Peer peer, WebSocket socket, CancellationToken token) {
		byte[] buffer = new byte[4096];
		using var frame = new MemoryStream();
		while (!token.IsCancellationRequested) {
			ValueWebSocketReceiveResult part = await socket.ReceiveAsync(buffer.AsMemory(), token);
			if (part.MessageType == WebSocketMessageType.Close || !Access.Current(db, peer.User)) {
				return;
			}
			if (frame.Length + part.Count > MAX_FRAME_BYTES) {
				using var close_timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
				try {
					await socket.CloseOutputAsync(WebSocketCloseStatus.MessageTooBig, "Frame exceeds 64 KiB limit", close_timeout.Token);
				}
				catch { }
				return;
			}
			frame.Write(buffer, 0, part.Count);
			if (part.EndOfMessage) {
				frame.Position = 0;
				try {
					using JsonDocument document = await JsonDocument.ParseAsync(frame, cancellationToken: token);
					if (document.RootElement.ValueKind == JsonValueKind.Object && document.RootElement.TryGetProperty("type", out JsonElement type) && type.ValueKind == JsonValueKind.String && type.GetString() == "ping") {
						peer.Queue.Writer.TryWrite(JsonSerializer.SerializeToUtf8Bytes(new { Event = "pong", Timestamp = db.Now }, Database.Json));
					}
				}
				catch (JsonException) {
					// Ignore malformed client frames instead of crashing the WebSocket loop.
				}
				frame.SetLength(0);
			}
		}
	}
}
