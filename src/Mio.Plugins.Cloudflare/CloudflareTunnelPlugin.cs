using System.Diagnostics;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Mio.Core.Domain;
using Mio.Core.Plugins;

namespace Mio.Plugins.Cloudflare;

/// <summary>Cloudflare Tunnel 内网穿透插件，托管 cloudflared 子进程并在断线/公网不可达时自愈重连。</summary>
public sealed partial class CloudflareTunnelPlugin : IChannelPlugin {
	public string ChannelId => "cloudflare";
	public string ChannelType => "cloudflare";
	public string DisplayName => "Cloudflare Tunnel";
	public bool SupportsMessaging => false;

	private readonly Lock Sync = new();
	private CancellationTokenSource? Lifetime;
	private CancellationTokenSource? RunCancel;
	private Task Worker = Task.CompletedTask;
	private Process? Child;
	private volatile ChannelStatus Status = new("offline", "");

	[GeneratedRegex(@"https://[a-z0-9-]+\.trycloudflare\.com", RegexOptions.IgnoreCase)]
	private static partial Regex QuickUrlRegex();

	private static string? Field(JsonObject? node, string key) {
		return node?[key]?.ToString();
	}

	private static string ResolveExecutable(JsonObject settings) {
		string? configured = Field(settings, "ExecutablePath");
		if (!string.IsNullOrWhiteSpace(configured)) {
			string full = Path.GetFullPath(configured);
			if (File.Exists(full)) {
				return full;
			}
			throw new FileNotFoundException("找不到 cloudflared 可执行文件：" + full);
		}
		return OperatingSystem.IsWindows() ? "cloudflared.exe" : "cloudflared";
	}

	private static (string? TokenFile, string? TokenValue) ResolveToken(JsonObject settings) {
		string? file = Field(settings, "TokenFile");
		if (!string.IsNullOrWhiteSpace(file)) {
			string full = Path.GetFullPath(file);
			if (File.Exists(full) && !string.IsNullOrWhiteSpace(File.ReadAllText(full))) {
				return (full, null);
			}
		}
		string? env = Field(settings, "TokenEnv");
		if (!string.IsNullOrWhiteSpace(env)) {
			string? secret = Environment.GetEnvironmentVariable(env);
			if (!string.IsNullOrWhiteSpace(secret)) {
				return (null, secret.Trim());
			}
		}
		return (null, null);
	}

	public Task StartAsync(ChannelContext context, CancellationToken cancellation_token) {
		cancellation_token.ThrowIfCancellationRequested();
		lock (Sync) {
			if (Lifetime is null) {
				Lifetime = new();
				Status = new("reconnecting", "正在启动 Cloudflare Tunnel");
				Worker = RunAsync(context, Lifetime.Token);
			}
		}
		return Task.CompletedTask;
	}

	/// <summary>启动并守护 cloudflared 隧道进程（支持 Named Tunnel 与临时 Quick Tunnel），异常退出后退避重启。</summary>
	private async Task RunAsync(ChannelContext context, CancellationToken token) {
		int backoff = 2;
		while (!token.IsCancellationRequested) {
			using var run_cancel = CancellationTokenSource.CreateLinkedTokenSource(token);
			lock (Sync) {
				RunCancel = run_cancel;
			}
			Process? process = null;
			try {
				JsonObject settings = context.Settings["Cloudflare"]?.AsObject()
					?? throw new InvalidDataException("缺少 Channels.Cloudflare 配置节");
				string exe = ResolveExecutable(settings);
				string protocol = Field(settings, "Protocol") is { Length: > 0 } proto ? proto : "http2";
				string edge_ip = Field(settings, "EdgeIpVersion") is { Length: > 0 } ip_ver ? ip_ver : "4";
				string? public_host = Field(settings, "PublicHost");
				string? metrics = Field(settings, "MetricsAddress");
				(string? token_file, string? token_value) = ResolveToken(settings);
				string local_url = Field(settings, "LocalUrl") is { Length: > 0 } local ? local : "http://127.0.0.1:18765";
				string health_path = Field(settings, "HealthCheckPath") is { Length: > 0 } custom_health ? custom_health : HostContract.HEALTH_PATH;
				int check_interval = int.TryParse(Field(settings, "HealthCheckIntervalSeconds"), out int sec) ? Math.Clamp(sec, 10, 300) : 20;
				bool public_probe = !string.Equals(Field(settings, "PublicProbeEnabled"), "false", StringComparison.OrdinalIgnoreCase);

				string log_dir = Path.Combine(context.Database.DirectoryPath, "logs");
				Directory.CreateDirectory(log_dir);
				string log_file = Path.Combine(log_dir, "cloudflared.log");

				var start = new ProcessStartInfo(exe) {
					UseShellExecute = false,
					CreateNoWindow = true,
					RedirectStandardError = true,
					RedirectStandardOutput = true,
					WorkingDirectory = context.Database.DirectoryPath
				};
				start.ArgumentList.Add("tunnel");
				start.ArgumentList.Add("--no-autoupdate");
				start.ArgumentList.Add("--protocol");
				start.ArgumentList.Add(protocol);
				start.ArgumentList.Add("--edge-ip-version");
				start.ArgumentList.Add(edge_ip);
				if (!string.IsNullOrWhiteSpace(metrics)) {
					start.ArgumentList.Add("--metrics");
					start.ArgumentList.Add(metrics);
				}
				bool named_tunnel = token_file is not null || token_value is not null;
				if (token_file is not null) {
					start.ArgumentList.Add("run");
					start.ArgumentList.Add("--token-file");
					start.ArgumentList.Add(token_file);
					Status = new("reconnecting", string.IsNullOrWhiteSpace(public_host) ? "正在连接 Named Tunnel" : $"正在连接 https://{public_host}");
				}
				else if (token_value is not null) {
					start.Environment["TUNNEL_TOKEN"] = token_value;
					start.ArgumentList.Add("run");
					Status = new("reconnecting", string.IsNullOrWhiteSpace(public_host) ? "正在连接 Named Tunnel" : $"正在连接 https://{public_host}");
				}
				else {
					start.ArgumentList.Add("--url");
					start.ArgumentList.Add(local_url);
					Status = new("reconnecting", "正在创建 Quick Tunnel 临时公网入口");
				}

				process = Process.Start(start) ?? throw new InvalidOperationException("无法启动 cloudflared 进程");
				lock (Sync) {
					Child = process;
				}

				using var log_gate = new SemaphoreSlim(1);
				Task stderr_task = PumpLogsAsync(process.StandardError, log_file, log_gate, public_host, run_cancel.Token);
				Task stdout_task = PumpLogsAsync(process.StandardOutput, log_file, log_gate, public_host, run_cancel.Token);
				Task health_task = MonitorHealthAsync(metrics, public_host, local_url, health_path, named_tunnel && public_probe, check_interval, run_cancel, process);

				await process.WaitForExitAsync(run_cancel.Token);
				await run_cancel.CancelAsync();
				await Task.WhenAll(stderr_task, stdout_task, health_task);

				if (!token.IsCancellationRequested) {
					int code = process.ExitCode;
					if (Status.State != "reconnecting") {
						Status = new("reconnecting", $"隧道进程退出（代码 {code}），{backoff}s 后重连", last_error: $"cloudflared exited with {code}");
					}
				}
			}
			catch (OperationCanceledException) when (token.IsCancellationRequested) {
				break;
			}
			catch (OperationCanceledException) {
				if (Status.LastError is null) {
					Status = new("reconnecting", "正在重连 Cloudflare Tunnel");
				}
				backoff = 2;
			}
			catch (Exception error) {
				Status = new("reconnecting", $"等待重连（{backoff}s 后）", last_error: error.Message);
			}
			finally {
				Terminate(process);
				lock (Sync) {
					if (ReferenceEquals(Child, process)) {
						Child = null;
					}
					if (ReferenceEquals(RunCancel, run_cancel)) {
						RunCancel = null;
					}
				}
				process?.Dispose();
			}

			if (!token.IsCancellationRequested) {
				try {
					await Task.Delay(TimeSpan.FromSeconds(backoff), token);
				}
				catch (OperationCanceledException) {
					break;
				}
				backoff = Math.Min(30, backoff * 2);
			}
		}
	}

	private async Task PumpLogsAsync(StreamReader reader, string log_file, SemaphoreSlim log_gate, string? public_host, CancellationToken token) {
		try {
			while (!token.IsCancellationRequested) {
				string? line = await reader.ReadLineAsync(token);
				if (line is null) {
					break;
				}
				await log_gate.WaitAsync(token);
				try {
					await File.AppendAllTextAsync(log_file, line + Environment.NewLine, token);
				}
				finally {
					log_gate.Release();
				}
				if (line.Contains("Registered tunnel connection", StringComparison.OrdinalIgnoreCase)) {
					string detail = string.IsNullOrWhiteSpace(public_host) ? "Named Tunnel 已连接" : $"已连接 https://{public_host}";
					Status = new("connected", detail, DateTimeOffset.UtcNow);
				}
				else if (line.Contains(" ERR ", StringComparison.Ordinal) && Status.State != "connected") {
					Status = new("reconnecting", string.IsNullOrWhiteSpace(public_host) ? "连接重试中" : $"正在重连 https://{public_host}", last_error: line.Length > 180 ? line[..180] : line);
				}
				else {
					Match match = QuickUrlRegex().Match(line);
					if (match.Success) {
						Status = new("connected", $"临时公网已连接 {match.Value}", DateTimeOffset.UtcNow);
					}
				}
			}
		}
		catch (OperationCanceledException) { }
	}

	/// <summary>定期检查 cloudflared /ready 指标及公网探活，连续异常时重启隧道进程。</summary>
	private async Task MonitorHealthAsync(string? metrics, string? public_host, string local_url, string health_path, bool public_probe, int interval_seconds, CancellationTokenSource run_cancel, Process process) {
		CancellationToken token = run_cancel.Token;
		if (string.IsNullOrWhiteSpace(metrics) && (!public_probe || string.IsNullOrWhiteSpace(public_host))) {
			return;
		}
		using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
		int zero_ready_streak = 0;
		int degraded_streak = 0;
		int public_fail_streak = 0;
		int tick = 0;
		try {
			await Task.Delay(TimeSpan.FromSeconds(Math.Max(20, interval_seconds)), token);
			while (!token.IsCancellationRequested && !process.HasExited) {
				tick++;
				if (!string.IsNullOrWhiteSpace(metrics)) {
					int ready_connections = await ProbeMetricsReadyAsync(http, metrics, token);
					if (ready_connections <= 0) {
						zero_ready_streak++;
						degraded_streak = 0;
						Status = new("reconnecting", $"检测到隧道无活跃连接（第 {zero_ready_streak}/3 次）", last_error: "cloudflared /ready 报告 0 条连接");
						if (zero_ready_streak >= 3) {
							Status = new("reconnecting", "检测到隧道断连，正在自动重连", last_error: "连续 3 次健康检查无活跃连接，触发自愈重连");
							Terminate(process);
							await run_cancel.CancelAsync();
							return;
						}
					}
					else {
						zero_ready_streak = 0;
						string label = string.IsNullOrWhiteSpace(public_host) ? "Named Tunnel" : $"https://{public_host}";
						if (ready_connections < 4) {
							degraded_streak++;
							Status = new("connected", $"已连接 {label}（部分断连：{ready_connections}/4 条连接）", Status.ConnectedAt ?? DateTimeOffset.UtcNow);
							if (ready_connections == 1 && degraded_streak >= 6) {
								Status = new("reconnecting", $"仅剩 1 条隧道连接持续异常，正在自动重建 {label}", last_error: "部分断连长时间未恢复，触发平滑重连");
								Terminate(process);
								await run_cancel.CancelAsync();
								return;
							}
						}
						else {
							degraded_streak = 0;
							Status = new("connected", $"已连接 {label}（{ready_connections} 条连接）", Status.ConnectedAt ?? DateTimeOffset.UtcNow);
						}
					}
				}

				if (public_probe && !string.IsNullOrWhiteSpace(public_host) && tick % 3 == 0) {
					string probe_suffix = health_path.StartsWith('/') ? health_path : "/" + health_path;
					bool public_ok = await ProbeEndpointAsync(http, $"https://{public_host}{probe_suffix}", token);
					if (public_ok) {
						public_fail_streak = 0;
					}
					else if (await ProbeEndpointAsync(http, local_url.TrimEnd('/') + probe_suffix, token)) {
						public_fail_streak++;
						if (public_fail_streak >= 2) {
							Status = new("reconnecting", $"公网 https://{public_host} 连续不可达，正在自动重连", last_error: "本机服务正常但公网探活连续失败，触发自愈重连");
							Terminate(process);
							await run_cancel.CancelAsync();
							return;
						}
					}
				}

				await Task.Delay(TimeSpan.FromSeconds(interval_seconds), token);
			}
		}
		catch (OperationCanceledException) { }
	}

	private static async Task<int> ProbeMetricsReadyAsync(HttpClient http, string metrics_addr, CancellationToken token) {
		try {
			string url = metrics_addr.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || metrics_addr.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
				? metrics_addr.TrimEnd('/') + "/ready"
				: "http://" + metrics_addr.TrimEnd('/') + "/ready";
			using HttpResponseMessage response = await http.GetAsync(url, token);
			string body = await response.Content.ReadAsStringAsync(token);
			JsonObject? json = JsonNode.Parse(body) as JsonObject;
			int ready = json?["readyConnections"]?.GetValue<int>() ?? (response.IsSuccessStatusCode ? 1 : 0);
			return response.IsSuccessStatusCode ? ready : 0;
		}
		catch {
			return 0;
		}
	}

	private static async Task<bool> ProbeEndpointAsync(HttpClient http, string url, CancellationToken token) {
		try {
			using HttpResponseMessage response = await http.GetAsync(url, token);
			return response.IsSuccessStatusCode;
		}
		catch {
			return false;
		}
	}

	private static void Terminate(Process? process) {
		if (process is null) {
			return;
		}
		try {
			if (!process.HasExited) {
				process.Kill(entireProcessTree: true);
				process.WaitForExit(3000);
			}
		}
		catch {
			// Process may have already exited.
		}
	}

	public async Task StopAsync() {
		Task worker;
		Process? child;
		lock (Sync) {
			Lifetime?.Cancel();
			RunCancel?.Cancel();
			child = Child;
			worker = Worker;
		}
		Terminate(child);
		try {
			await worker;
		}
		catch (OperationCanceledException) { }
		lock (Sync) {
			Lifetime?.Dispose();
			Lifetime = null;
			Status = new("offline", "");
		}
	}

	public Task ReconnectAsync() {
		lock (Sync) {
			if (RunCancel is not null) {
				Status = new("reconnecting", "正在重连 Cloudflare Tunnel");
				RunCancel.Cancel();
			}
			Terminate(Child);
		}
		return Task.CompletedTask;
	}

	public ChannelStatus GetStatus() {
		return Status;
	}

	public Task<DeliveryReceipt> SendAsync(OutboundMessage message, CancellationToken cancellation_token) {
		return Task.FromResult(new DeliveryReceipt("failed", null, "Cloudflare Tunnel 为网络隧道插件，不用于发送聊天消息", "not_a_messaging_channel"));
	}
}
