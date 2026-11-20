using System.Diagnostics;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Mio.Core.Plugins;

namespace Mio.Plugins.Cloudflare;

public sealed partial class CloudflareTunnelPlugin : IChannelPlugin {
	public string ChannelId => "cloudflare";
	public string ChannelType => "cloudflare";
	public string DisplayName => "Cloudflare Tunnel";

	private readonly Lock Sync = new();
	private CancellationTokenSource? Lifetime;
	private CancellationTokenSource? RunCancel;
	private Task Worker = Task.CompletedTask;
	private Process? Child;
	private volatile ChannelStatus Status = new("offline", "");

	[GeneratedRegex(@"https://[a-z0-9-]+\.trycloudflare\.com", RegexOptions.IgnoreCase)]
	private static partial Regex QuickUrlRegex();

	private static string? Field(JsonObject? node, string key) {
		return node?.FirstOrDefault(pair => pair.Key.Equals(key, StringComparison.OrdinalIgnoreCase)).Value?.ToString();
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

	private static string? ResolveTokenFile(JsonObject settings, string state_dir) {
		string? file = Field(settings, "TokenFile");
		if (!string.IsNullOrWhiteSpace(file)) {
			string full = Path.GetFullPath(file);
			if (File.Exists(full) && !string.IsNullOrWhiteSpace(File.ReadAllText(full))) {
				return full;
			}
		}
		string? env = Field(settings, "TokenEnv");
		if (!string.IsNullOrWhiteSpace(env)) {
			string? secret = Environment.GetEnvironmentVariable(env);
			if (!string.IsNullOrWhiteSpace(secret)) {
				string dir = Path.Combine(state_dir, "cloudflared");
				Directory.CreateDirectory(dir);
				string temp = Path.Combine(dir, "env-tunnel.token");
				File.WriteAllText(temp, secret.Trim());
				return temp;
			}
		}
		return null;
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

	private async Task RunAsync(ChannelContext context, CancellationToken token) {
		int backoff = 2;
		while (!token.IsCancellationRequested) {
			using var run_cancel = CancellationTokenSource.CreateLinkedTokenSource(token);
			lock (Sync) {
				RunCancel = run_cancel;
			}
			Process? process = null;
			try {
				JsonObject settings = context.Settings.FirstOrDefault(pair => pair.Key.Equals("Cloudflare", StringComparison.OrdinalIgnoreCase)).Value?.AsObject()
					?? throw new InvalidDataException("缺少 Channels.Cloudflare 配置节");
				string exe = ResolveExecutable(settings);
				string protocol = Field(settings, "Protocol") is { Length: > 0 } proto ? proto : "http2";
				string edge_ip = Field(settings, "EdgeIpVersion") is { Length: > 0 } ip_ver ? ip_ver : "4";
				string? public_host = Field(settings, "PublicHost");
				string? metrics = Field(settings, "MetricsAddress");
				string? token_file = ResolveTokenFile(settings, context.Database.DirectoryPath);
				string local_url = Field(settings, "LocalUrl") is { Length: > 0 } local ? local : "http://127.0.0.1:18765";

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
				if (token_file is not null) {
					start.ArgumentList.Add("run");
					start.ArgumentList.Add("--token-file");
					start.ArgumentList.Add(token_file);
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

				Task stderr_task = PumpLogsAsync(process.StandardError, log_file, public_host, run_cancel.Token);
				Task stdout_task = PumpLogsAsync(process.StandardOutput, log_file, public_host, run_cancel.Token);

				await process.WaitForExitAsync(run_cancel.Token);
				await Task.WhenAll(stderr_task, stdout_task);

				if (!run_cancel.Token.IsCancellationRequested) {
					int code = process.ExitCode;
					Status = new("reconnecting", $"隧道进程退出（代码 {code}），{backoff}s 后重连", last_error: $"cloudflared exited with {code}");
				}
			}
			catch (OperationCanceledException) when (token.IsCancellationRequested) {
				break;
			}
			catch (OperationCanceledException) {
				Status = new("reconnecting", "正在重连 Cloudflare Tunnel");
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

	private async Task PumpLogsAsync(StreamReader reader, string log_file, string? public_host, CancellationToken token) {
		try {
			while (!token.IsCancellationRequested) {
				string? line = await reader.ReadLineAsync(token);
				if (line is null) {
					break;
				}
				try {
					await File.AppendAllTextAsync(log_file, line + Environment.NewLine, token);
				}
				catch {
					// Ignore transient log file contention.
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
