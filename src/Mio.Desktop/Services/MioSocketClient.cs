using System.Net.WebSockets;
using System.Text;
using System.Text.Json;

namespace Mio.Desktop.Services;

public enum SocketConnectionState {
	Disconnected,
	Connecting,
	Connected,
	Reconnecting
}

/// <summary>ProjectMio WebSocket 实时事件客户端：共享 Cookie、25s 心跳、指数退避重连。</summary>
public sealed class MioSocketClient : IDisposable {
	private static readonly JsonSerializerOptions JsonOptions = new() {
		PropertyNameCaseInsensitive = true
	};

	private readonly MioApiClient Api;
	private CancellationTokenSource? LoopCts;
	private Task? LoopTask;
	private bool HadConnectedOnce;

	public SocketConnectionState State { get; private set; } = SocketConnectionState.Disconnected;

	public event Action<SocketConnectionState>? ConnectionStateChanged;
	public event Action<WsEnvelope>? EnvelopeReceived;
	public event Action? Reconnected;

	public MioSocketClient(MioApiClient api) {
		Api = api;
	}

	public void Start() {
		if (LoopTask is not null) {
			return;
		}
		LoopCts = new CancellationTokenSource();
		LoopTask = Task.Run(() => RunLoopAsync(LoopCts.Token));
	}

	public async Task StopAsync() {
		CancellationTokenSource? cts = LoopCts;
		Task? task = LoopTask;
		LoopCts = null;
		LoopTask = null;
		if (cts is not null) {
			await cts.CancelAsync();
			cts.Dispose();
		}
		if (task is not null) {
			try {
				await task;
			}
			catch {
				// Ignore cancellation.
			}
		}
		SetState(SocketConnectionState.Disconnected);
	}

	private void SetState(SocketConnectionState next) {
		if (State == next) {
			return;
		}
		State = next;
		ConnectionStateChanged?.Invoke(next);
	}

	private async Task RunLoopAsync(CancellationToken ct) {
		int attempt = 0;
		while (!ct.IsCancellationRequested) {
			try {
				SetState(attempt == 0 ? SocketConnectionState.Connecting : SocketConnectionState.Reconnecting);

				bool authed = await Api.EnsureAuthenticatedAsync(force: attempt > 0, ct);
				if (!authed) {
					attempt++;
					int waitMs = Math.Min(15000, 1000 * (1 << Math.Min(attempt - 1, 4)));
					await Task.Delay(waitMs, ct);
					continue;
				}

				using var ws = new ClientWebSocket();
				ws.Options.Cookies = Api.Cookies;
				ws.Options.SetRequestHeader("Origin", Api.BaseUri.GetLeftPart(UriPartial.Authority));
				var wsUri = new Uri($"ws://{Api.BaseUri.Host}:{Api.BaseUri.Port}/api/ws");
				await ws.ConnectAsync(wsUri, ct);

				bool isReconnect = HadConnectedOnce;
				HadConnectedOnce = true;
				attempt = 0;
				SetState(SocketConnectionState.Connected);
				if (isReconnect) {
					Reconnected?.Invoke();
				}

				using var pingCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
				Task pingTask = Task.Run(() => PingLoopAsync(ws, pingCts.Token), pingCts.Token);

				await ReceiveLoopAsync(ws, ct);

				await pingCts.CancelAsync();
				try {
					await pingTask;
				}
				catch {
					// Ignore ping stop.
				}
			}
			catch (OperationCanceledException) when (ct.IsCancellationRequested) {
				break;
			}
			catch {
				// Reconnect with backoff.
			}

			if (ct.IsCancellationRequested) {
				break;
			}

			attempt++;
			SetState(SocketConnectionState.Reconnecting);
			int delayMs = Math.Min(15000, 1000 * (1 << Math.Min(attempt - 1, 4)));
			try {
				await Task.Delay(delayMs, ct);
			}
			catch (OperationCanceledException) {
				break;
			}
		}
		SetState(SocketConnectionState.Disconnected);
	}

	private static async Task PingLoopAsync(ClientWebSocket ws, CancellationToken ct) {
		byte[] pingBytes = Encoding.UTF8.GetBytes("""{"type":"ping"}""");
		while (!ct.IsCancellationRequested && ws.State == WebSocketState.Open) {
			await Task.Delay(TimeSpan.FromSeconds(25), ct);
			if (ws.State == WebSocketState.Open) {
				await ws.SendAsync(pingBytes, WebSocketMessageType.Text, endOfMessage: true, ct);
			}
		}
	}

	private async Task ReceiveLoopAsync(ClientWebSocket ws, CancellationToken ct) {
		byte[] buffer = new byte[16 * 1024];
		using var ms = new MemoryStream();
		while (!ct.IsCancellationRequested && ws.State == WebSocketState.Open) {
			ms.SetLength(0);
			WebSocketReceiveResult result;
			do {
				result = await ws.ReceiveAsync(buffer, ct);
				if (result.MessageType == WebSocketMessageType.Close) {
					return;
				}
				ms.Write(buffer, 0, result.Count);
			}
			while (!result.EndOfMessage);

			if (result.MessageType != WebSocketMessageType.Text) {
				continue;
			}

			try {
				string json = Encoding.UTF8.GetString(ms.ToArray());
				WsEnvelope? envelope = JsonSerializer.Deserialize<WsEnvelope>(json, JsonOptions);
				if (envelope is not null && !string.IsNullOrWhiteSpace(envelope.Event)) {
					EnvelopeReceived?.Invoke(envelope);
				}
			}
			catch {
				// Ignore malformed frames.
			}
		}
	}

	public void Dispose() {
		LoopCts?.Cancel();
		LoopCts?.Dispose();
	}
}
