using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;

namespace Mio.Tray;

/// <summary>Windows 系统托盘生命周期控制器，负责守护 Mio.Host 子进程、管理右键菜单及免密打开 WebUI。</summary>
internal sealed class TrayApplication : ApplicationContext {
	private readonly string Config;
	private readonly string State;
	private readonly int Port;
	private readonly string? PublicUrl;
	private readonly string? Territory;
	private readonly HttpClient Client;
	private readonly HttpClient StatusClient;
	private readonly Icon AppIcon;
	private readonly Image? Avatar;
	private readonly ContextMenuStrip Menu;
	private readonly NotifyIcon Icon;
	private readonly StatusPopupForm Popup;
	private readonly System.Windows.Forms.Timer Monitor = new() { Interval = 500 };
	private readonly ToolStripMenuItem HeaderItem;
	private Process? Child;
	private bool StatusAuthenticated;

	internal TrayApplication(string config, string state, int port, string? public_url, string? territory) {
		Config = config;
		State = state;
		Port = port;
		PublicUrl = public_url;
		Territory = territory;

		var base_uri = new Uri($"http://127.0.0.1:{port}");
		Client = new() { BaseAddress = base_uri, Timeout = TimeSpan.FromSeconds(6) };
		StatusClient = new(new HttpClientHandler { CookieContainer = new CookieContainer(), AllowAutoRedirect = true }) { BaseAddress = base_uri, Timeout = TimeSpan.FromSeconds(5) };

		AppIcon = MioTheme.LoadAppIcon();
		Avatar = MioTheme.LoadAvatar();

		Menu = new ContextMenuStrip {
			Renderer = new MioMenuRenderer(),
			ShowImageMargin = false,
			Font = new Font("Microsoft YaHei UI", 9.3f),
			Padding = new Padding(4, 6, 4, 6)
		};

		HeaderItem = new ToolStripMenuItem($"御坂澪 · ProjectMio  (:{port})") {
			Enabled = false,
			Font = new Font("Microsoft YaHei UI", 9f, FontStyle.Bold)
		};
		Menu.Items.Add(HeaderItem);
		Menu.Items.Add(new ToolStripSeparator());

		Popup = new StatusPopupForm(
			AppIcon,
			Avatar,
			port,
			PublicUrl,
			Territory,
			FetchStatusAsync,
			() => UiAsync(OpenAsync),
			string.IsNullOrWhiteSpace(PublicUrl) ? null : () => Open(PublicUrl),
			string.IsNullOrWhiteSpace(Territory) ? null : () => { Directory.CreateDirectory(Territory); Open(Territory); },
			() => UiAsync(RestartChildAsync),
			OpenLogs,
			() => UiAsync(QuitAsync));

		var open_item = new ToolStripMenuItem("打开本机 WebUI", null, async (_, _) => await UiAsync(OpenAsync)) {
			Font = new Font("Microsoft YaHei UI", 9.3f, FontStyle.Bold)
		};
		Menu.Items.Add(open_item);
		if (!string.IsNullOrWhiteSpace(PublicUrl)) {
			string public_url_target = PublicUrl;
			Menu.Items.Add(new ToolStripMenuItem($"打开公网 ({new Uri(public_url_target).Host})", null, (_, _) => Open(public_url_target)));
		}
		Menu.Items.Add(new ToolStripMenuItem("查看运行状态面板", null, async (_, _) => await Popup.ToggleNearTrayAsync()));
		Menu.Items.Add(new ToolStripSeparator());
		if (!string.IsNullOrWhiteSpace(Territory)) {
			string territory_dir = Territory;
			Menu.Items.Add(new ToolStripMenuItem($"打开澪的领地 ({territory_dir})", null, (_, _) => {
				Directory.CreateDirectory(territory_dir);
				Open(territory_dir);
			}));
		}
		Menu.Items.Add(new ToolStripMenuItem("打开日志目录", null, (_, _) => OpenLogs()));
		Menu.Items.Add(new ToolStripMenuItem("重启宿主", null, async (_, _) => await UiAsync(RestartChildAsync)));
		Menu.Items.Add(new ToolStripSeparator());
		Menu.Items.Add(new ToolStripMenuItem("完整退出 ProjectMio", null, async (_, _) => await UiAsync(QuitAsync)) { Tag = "danger" });

		Icon = new() {
			Text = $"御坂澪 · ProjectMio (:{port})",
			Icon = AppIcon,
			ContextMenuStrip = Menu
		};
		Icon.MouseClick += async (_, e) => {
			if (e.Button == MouseButtons.Left) {
				try {
					await Popup.ToggleNearTrayAsync();
				}
				catch { }
			}
		};
		Icon.DoubleClick += async (_, _) => {
			Popup.Hide();
			await UiAsync(OpenAsync);
		};

		Monitor.Tick += (_, _) => {
			if (Child is { HasExited: true }) {
				bool restart = Child.ExitCode == 75;
				int code = Child.ExitCode;
				Child.Dispose();
				Child = null;
				StatusAuthenticated = false;
				if (restart) {
					try {
						StartChild();
					}
					catch (Exception error) {
						Icon.ShowBalloonTip(3500, "ProjectMio 宿主重启失败", error.Message, ToolTipIcon.Error);
					}
				}
				else if (code != 0) {
					Icon.ShowBalloonTip(3500, "ProjectMio 宿主已停止", $"宿主退出（代码 {code}），可从托盘点击「重启宿主」。", ToolTipIcon.Warning);
				}
			}
		};

		StartChild();
		Icon.Visible = true;
		Monitor.Start();
		_ = AutoOpenOnStartAsync();
	}

	private void OpenLogs() {
		string path = Path.Combine(State, "logs");
		Directory.CreateDirectory(path);
		Open(path);
	}

	private async Task RestartChildAsync() {
		StatusAuthenticated = false;
		await StopChildAsync();
		StartChild();
		Icon.ShowBalloonTip(2500, "御坂澪 · ProjectMio", "正在重启本地宿主进程…", ToolTipIcon.Info);
	}

	private async Task QuitAsync() {
		await StopChildAsync();
		ExitThread();
	}

	/// <summary>通过 tray.secret 申请一次性登录票据并用 Cookie 登录本机 API 获取运行状态。</summary>
	private async Task<JsonObject?> FetchStatusAsync() {
		try {
			if (!StatusAuthenticated) {
				string secret_file = Path.Combine(State, "tray.secret");
				if (!File.Exists(secret_file)) {
					return null;
				}
				using var req = new HttpRequestMessage(HttpMethod.Post, "/api/auth/tray-ticket");
				req.Headers.Add("X-Mio-Tray-Secret", (await File.ReadAllTextAsync(secret_file)).Trim());
				using HttpResponseMessage ticket_resp = await StatusClient.SendAsync(req);
				if (!ticket_resp.IsSuccessStatusCode) {
					return null;
				}
				JsonObject? ticket = await ticket_resp.Content.ReadFromJsonAsync<JsonObject>();
				string? login_url = ticket?["login_url"]?.ToString();
				if (string.IsNullOrWhiteSpace(login_url)) {
					return null;
				}
				using HttpResponseMessage redeem = await StatusClient.GetAsync(login_url);
				if (!redeem.IsSuccessStatusCode) {
					return null;
				}
				StatusAuthenticated = true;
			}
			using HttpResponseMessage response = await StatusClient.GetAsync("/api/status");
			if (response.StatusCode == HttpStatusCode.Unauthorized) {
				StatusAuthenticated = false;
				return null;
			}
			return response.IsSuccessStatusCode ? await response.Content.ReadFromJsonAsync<JsonObject>() : null;
		}
		catch {
			StatusAuthenticated = false;
			return null;
		}
	}

	private async Task AutoOpenOnStartAsync() {
		string secret = Path.Combine(State, "tray.secret");
		DateTime deadline = DateTime.UtcNow.AddSeconds(15);
		while (DateTime.UtcNow < deadline) {
			bool running;
			try {
				Process? child = Child;
				running = child is not null && !child.HasExited;
			}
			catch (ObjectDisposedException) {
				running = false;
			}
			if (!running) {
				return;
			}
			bool ready = false;
			try {
				if (File.Exists(secret)) {
					using HttpResponseMessage probe = await Client.GetAsync("/api/auth/bootstrap-status");
					ready = probe.IsSuccessStatusCode;
				}
			}
			catch {
				// Host is still starting up.
			}
			if (ready) {
				HeaderItem.Text = $"御坂澪 · 运行中 (:{Port})";
				Icon.ShowBalloonTip(2500, "御坂澪已上线", "左键单击托盘看状态，双击随时打开工作台。", ToolTipIcon.Info);
				await UiAsync(OpenAsync);
				return;
			}
			await Task.Delay(350);
		}
	}

	internal static async Task OpenBrowserAsync(string state, int port) {
		using var client = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{port}"), Timeout = TimeSpan.FromSeconds(5) };
		string secret = Path.Combine(state, "tray.secret");
		if (File.Exists(secret)) {
			try {
				using var request = new HttpRequestMessage(HttpMethod.Post, "/api/auth/tray-ticket");
				request.Headers.Add("X-Mio-Tray-Secret", (await File.ReadAllTextAsync(secret)).Trim());
				using HttpResponseMessage response = await client.SendAsync(request);
				if (response.IsSuccessStatusCode) {
					JsonObject ticket = (await response.Content.ReadFromJsonAsync<JsonObject>())!;
					Open(ticket["login_url"]!.ToString());
					return;
				}
			}
			catch {
				// Fallback to opening base URL directly.
			}
		}
		Open($"http://127.0.0.1:{port}/");
	}

	private async Task UiAsync(Func<Task> action) {
		if (!Menu.Enabled) {
			return;
		}
		Menu.Enabled = false;
		try {
			await action();
		}
		catch (Exception error) {
			Icon.ShowBalloonTip(3500, "ProjectMio 提示", error.Message, ToolTipIcon.Warning);
		}
		finally {
			Menu.Enabled = true;
		}
	}

	private static void Open(string target) {
		Process.Start(new ProcessStartInfo(target) { UseShellExecute = true })?.Dispose();
	}

	/// <summary>向本机宿主兑换免密登录链接并调用系统默认浏览器打开 WebUI。</summary>
	private async Task OpenAsync() {
		using var request = new HttpRequestMessage(HttpMethod.Post, "/api/auth/tray-ticket");
		request.Headers.Add("X-Mio-Tray-Secret", (await File.ReadAllTextAsync(Path.Combine(State, "tray.secret"))).Trim());
		using HttpResponseMessage response = await Client.SendAsync(request);
		response.EnsureSuccessStatusCode();
		JsonObject ticket = (await response.Content.ReadFromJsonAsync<JsonObject>())!;
		Open(ticket["login_url"]!.ToString());
	}

	/// <summary>启动 Mio.Host 后台进程（用 stdin 管道感知托盘退出）。</summary>
	private void StartChild() {
		string directory = Path.GetDirectoryName(Config)!;
		var output = new DirectoryInfo(AppContext.BaseDirectory);
		string[] locations = [output.FullName, directory, Path.GetFullPath(Path.Combine(output.FullName, "..", "..", "..", "..", "Mio.Host", "bin", output.Parent!.Name, "net10.0"))];
		string binary = locations.SelectMany(location => new[] { Path.Combine(location, "Mio.Host.exe"), Path.Combine(location, "Mio.Host.dll") }).FirstOrDefault(File.Exists) ?? throw new FileNotFoundException("找不到 Mio.Host");
		bool dll = binary.EndsWith(".dll", StringComparison.OrdinalIgnoreCase);
		var start = new ProcessStartInfo(dll ? "dotnet" : binary) { WorkingDirectory = directory, UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true };
		if (dll) {
			start.ArgumentList.Add(binary);
		}
		start.ArgumentList.Add("run");
		start.ArgumentList.Add("--tray-config");
		start.ArgumentList.Add(Config);
		Child = Process.Start(start)!;
	}

	private async Task StopChildAsync() {
		Process? child = Child;
		Child = null;
		if (child is not null) {
			using (child) {
				try {
					child.StandardInput.Close();
				}
				catch { }
				using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
				try {
					await child.WaitForExitAsync(timeout.Token);
				}
				catch (OperationCanceledException) {
					try {
						if (!child.HasExited) {
							child.Kill(true);
						}
					}
					catch { }
				}
			}
		}
	}

	protected override void Dispose(bool disposing) {
		if (disposing) {
			Monitor.Dispose();
			Popup.Dispose();
			Icon.Dispose();
			Menu.Dispose();
			Client.Dispose();
			StatusClient.Dispose();
			Avatar?.Dispose();
			AppIcon.Dispose();
			Child?.Dispose();
		}
		base.Dispose(disposing);
	}
}
