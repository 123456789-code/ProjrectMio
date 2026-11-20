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

internal sealed class SocketHub(Database db, ApprovalService approvals, IHostApplicationLifetime lifetime) : IRealtimeSink {
	private sealed class Peer(ClaimsPrincipal user) {
		public ClaimsPrincipal User { get; } = user;
		public Channel<byte[]> Queue { get; } = Channel.CreateUnbounded<byte[]>(new UnboundedChannelOptions { SingleReader = true });
	}

	private readonly ConcurrentDictionary<Peer, byte> Peers = new();

	public void Start() {
		approvals.Changed += AdminEvent;
	}

	public void Stop() {
		approvals.Changed -= AdminEvent;
	}

	public void AdminEvent(string name, object data) {
		Publish(name, data, user => user.IsInRole("superadmin") || user.IsInRole("owner") || user.IsInRole("root"));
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

	public void ConversationEvent(string name, string conversation_id, object data, bool include_root = false) {
		using SqlSession session = db.Open();
		Publish(name, data, user => (include_root && (user.IsInRole("root") || user.IsInRole("superadmin"))) || ChatRepository.CanRead(session, user.FindFirstValue(ClaimTypes.Role)!, user.FindFirstValue("person_id"), conversation_id));
	}

	public async Task ConnectAsync(HttpContext context) {
		if (!context.WebSockets.IsWebSocketRequest) {
			throw DomainError.Invalid("需要 WebSocket 连接");
		}
		using WebSocket socket = await context.WebSockets.AcceptWebSocketAsync();
		using var cancel = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted, lifetime.ApplicationStopping);
		var peer = new Peer(context.User);
		using (SqlSession session = db.Open()) {
			peer.Queue.Writer.TryWrite(Encode("hello", new { ServerVersion = "1.0.0", Role = context.Role(), UnreadApprovals = context.Role() is "superadmin" or "root" or "owner" ? session.Count("SELECT count(*) FROM approvals WHERE status='pending' AND expires_at>$p0", db.Now) : 0 }));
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
				await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, CancellationToken.None);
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
			frame.Write(buffer, 0, part.Count);
			if (part.EndOfMessage) {
				frame.Position = 0;
				using JsonDocument document = await JsonDocument.ParseAsync(frame, cancellationToken: token);
				if (document.RootElement.TryGetProperty("type", out JsonElement type) && type.GetString() == "ping") {
					peer.Queue.Writer.TryWrite(JsonSerializer.SerializeToUtf8Bytes(new { Event = "pong", Timestamp = db.Now }, Database.Json));
				}
				frame.SetLength(0);
			}
		}
	}
}
