using System.Diagnostics;
using System.Net.Http.Json;
using System.Text.Json.Nodes;

namespace Mio.Tray;

internal sealed class TrayApplication : ApplicationContext {
	private readonly string Config;
	private readonly string State;
	private readonly HttpClient Client;
	private readonly ContextMenuStrip Menu = new();
	private readonly NotifyIcon Icon;
	private readonly System.Windows.Forms.Timer Monitor = new() { Interval = 500 };
	private Process? Child;

	internal TrayApplication(string config, string state, int port) {
		Config = config;
		State = state;
		Client = new() { BaseAddress = new Uri($"http://127.0.0.1:{port}") };
		Icon = new() { Text = "ProjectMio", Icon = SystemIcons.Application, ContextMenuStrip = Menu };
		Menu.Items.Add("打开 WebUI", null, async (_, _) => await UiAsync(OpenAsync));
		Menu.Items.Add("重启宿主", null, async (_, _) => await UiAsync(async () => {
			await StopChildAsync();
			StartChild();
		}));
		Menu.Items.Add("打开日志目录", null, async (_, _) => await UiAsync(() => {
			string path = Path.Combine(State, "logs");
			Directory.CreateDirectory(path);
			Open(path);
			return Task.CompletedTask;
		}));
		Menu.Items.Add("完整退出", null, async (_, _) => await UiAsync(async () => {
			await StopChildAsync();
			ExitThread();
		}));
		Icon.DoubleClick += async (_, _) => await UiAsync(OpenAsync);
		Monitor.Tick += (_, _) => {
			if (Child is { HasExited: true }) {
				bool restart = Child.ExitCode == 75;
				Child.Dispose();
				Child = null;
				if (restart) {
					StartChild();
				}
			}
		};
		StartChild();
		Icon.Visible = true;
		Monitor.Start();
		_ = AutoOpenOnStartAsync();
	}

	private async Task AutoOpenOnStartAsync() {
		string secret = Path.Combine(State, "tray.secret");
		DateTime deadline = DateTime.UtcNow.AddSeconds(15);
		while (DateTime.UtcNow < deadline && Child is { HasExited: false }) {
			try {
				if (File.Exists(secret)) {
					using HttpResponseMessage probe = await Client.GetAsync("/api/auth/bootstrap-status");
					if (probe.IsSuccessStatusCode) {
						await OpenAsync();
						return;
					}
				}
			}
			catch {
				// Host is still starting up.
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
			MessageBox.Show(error.Message, "ProjectMio");
		}
		finally {
			Menu.Enabled = true;
		}
	}

	private static void Open(string target) {
		Process.Start(new ProcessStartInfo(target) { UseShellExecute = true })?.Dispose();
	}

	private async Task OpenAsync() {
		using var request = new HttpRequestMessage(HttpMethod.Post, "/api/auth/tray-ticket");
		request.Headers.Add("X-Mio-Tray-Secret", (await File.ReadAllTextAsync(Path.Combine(State, "tray.secret"))).Trim());
		using HttpResponseMessage response = await Client.SendAsync(request);
		response.EnsureSuccessStatusCode();
		JsonObject ticket = (await response.Content.ReadFromJsonAsync<JsonObject>())!;
		Open(ticket["login_url"]!.ToString());
	}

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
				child.StandardInput.Close();
				await child.WaitForExitAsync();
			}
		}
	}

	protected override void Dispose(bool disposing) {
		if (disposing) {
			Monitor.Dispose();
			Icon.Dispose();
			Menu.Dispose();
			Client.Dispose();
			Child?.Dispose();
		}
		base.Dispose(disposing);
	}
}
