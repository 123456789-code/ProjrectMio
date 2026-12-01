using System.IO.Pipes;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Platform;
using Avalonia.Threading;
using Mio.Desktop.Services;
using Mio.Desktop.Views;
using TKCode.Arc;

namespace Mio.Desktop;

public sealed partial class App : Application {
	private TrayIcon? Tray;
	private MainWindow? MainWin;
	private MioApiClient? Api;
	private MioSocketClient? Socket;
	private CancellationTokenSource? PipeCts;

	public override void Initialize() {
		AvaloniaXamlLoader.Load(this);
	}

	public override void OnFrameworkInitializationCompleted() {
		if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop) {
			desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;

			DesktopSettings settings = DesktopSettings.Load();
			ApplyArcTheme(settings);

			HostConfigInfo hostConfig = Program.ResolvedConfig!;
			Api = new MioApiClient(hostConfig);
			Socket = new MioSocketClient(Api);
			var notifications = new NotificationService(settings);

			MainWin = new MainWindow(hostConfig, settings, Api, Socket, notifications);
			desktop.MainWindow = MainWin;

			SetupTrayIcon(desktop, hostConfig);
			StartSingleInstancePipeListener(Program.InstancePipeName!);

			// 桌面端被用户打开时自动弹出原生对话窗；仅在 --silent 静默开机自启时不弹窗。
			if (!Program.StartSilent) {
				MainWin.Show();
				MainWin.Activate();
			}

			desktop.Exit += (_, _) => Cleanup();
		}

		base.OnFrameworkInitializationCompleted();
	}

	public static void ApplyArcTheme(DesktopSettings settings) {
		ArcAppearance appearance = Enum.TryParse(settings.Appearance, true, out ArcAppearance a)
			? a
			: ArcAppearance.System;
		ArcAccentPreset accent = Enum.TryParse(settings.Accent, true, out ArcAccentPreset p)
			? p
			: ArcAccentPreset.Blue;

		ArcTheme.Apply(t => t.Appearance(appearance).Accent(accent));
	}

	private void SetupTrayIcon(IClassicDesktopStyleApplicationLifetime desktop, HostConfigInfo hostConfig) {
		using Stream iconStream = AssetLoader.Open(new Uri("avares://Mio.Desktop/Assets/mio.ico"));
		var menu = new NativeMenu();

		var openChatItem = new NativeMenuItem("打开御坂澪对话窗口");
		openChatItem.Click += (_, _) => MainWin?.BringToFront();
		menu.Add(openChatItem);

		var approvalsItem = new NativeMenuItem("权限审批中心");
		approvalsItem.Click += (_, _) => MainWin?.BringToFront(openDrawer: "approvals");
		menu.Add(approvalsItem);

		var statusItem = new NativeMenuItem("运行状态与通道");
		statusItem.Click += (_, _) => MainWin?.BringToFront(openDrawer: "status");
		menu.Add(statusItem);

		menu.Add(new NativeMenuItemSeparator());

		var webUiItem = new NativeMenuItem("在浏览器打开完整 WebUI");
		webUiItem.Click += async (_, _) => {
			if (Api is not null) {
				await Api.OpenWebUiAsync();
			}
		};
		menu.Add(webUiItem);

		if (!string.IsNullOrWhiteSpace(hostConfig.TerritoryRoot)) {
			var territoryItem = new NativeMenuItem("打开澪的领地目录");
			territoryItem.Click += (_, _) => {
				Directory.CreateDirectory(hostConfig.TerritoryRoot);
				MioApiClient.OpenExternal(hostConfig.TerritoryRoot);
			};
			menu.Add(territoryItem);
		}

		var settingsItem = new NativeMenuItem("桌面端设置（开机自启 / 通知）");
		settingsItem.Click += (_, _) => MainWin?.BringToFront(openDrawer: "settings");
		menu.Add(settingsItem);

		menu.Add(new NativeMenuItemSeparator());

		var exitItem = new NativeMenuItem("退出桌面端（不影响独立运行的宿主）");
		exitItem.Click += (_, _) => {
			MainWin?.RequestRealClose();
			desktop.Shutdown();
		};
		menu.Add(exitItem);

		Tray = new TrayIcon {
			Icon = new WindowIcon(iconStream),
			ToolTipText = $"御坂澪 · ProjectMio (:{hostConfig.Port})",
			Menu = menu,
			IsVisible = true
		};
		Tray.Clicked += (_, _) => MainWin?.BringToFront();
	}

	private void StartSingleInstancePipeListener(string pipeName) {
		PipeCts = new CancellationTokenSource();
		CancellationToken ct = PipeCts.Token;
		_ = Task.Run(async () => {
			while (!ct.IsCancellationRequested) {
				try {
					using var server = new NamedPipeServerStream(pipeName, PipeDirection.In, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
					await server.WaitForConnectionAsync(ct);
					using var reader = new StreamReader(server, Encoding.UTF8);
					string? cmd = await reader.ReadLineAsync(ct);
					if (string.Equals(cmd, "SHOW", StringComparison.OrdinalIgnoreCase)) {
						Dispatcher.UIThread.Post(() => MainWin?.BringToFront());
					}
				}
				catch (OperationCanceledException) {
					break;
				}
				catch {
					await Task.Delay(300, ct);
				}
			}
		}, ct);
	}

	private void Cleanup() {
		PipeCts?.Cancel();
		PipeCts?.Dispose();
		if (Tray is not null) {
			Tray.IsVisible = false;
			Tray.Dispose();
			Tray = null;
		}
		Socket?.Dispose();
		Api?.Dispose();
	}
}
