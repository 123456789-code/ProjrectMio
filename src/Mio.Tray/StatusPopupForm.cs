using System.Drawing.Drawing2D;
using System.Text.Json.Nodes;

namespace Mio.Tray;

/// <summary>托盘左键弹出状态卡片，展示内核/通道实时状态及常用快捷操作。</summary>
internal sealed class StatusPopupForm : Form {
	private readonly Image? Avatar;
	private readonly Label Subtitle = new();
	private readonly Label EngineLine = new();
	private readonly Label UsageLine = new();
	private readonly FlowLayoutPanel ChannelsPanel = new();
	private readonly Font ChannelFont = new("Microsoft YaHei UI", 8.5f);
	private readonly Func<Task<JsonObject?>> FetchStatus;
	private readonly Func<Task> OpenWebUi;
	private readonly Action? OpenPublicUrl;
	private readonly Action? OpenTerritory;
	private readonly Func<Task> RestartHost;
	private readonly Action OpenLogs;
	private readonly Func<Task> QuitApp;
	private readonly string PortLabel;
	private bool Refreshing;

	internal StatusPopupForm(
		Icon app_icon,
		Image? avatar,
		int port,
		string? public_url,
		string? territory,
		Func<Task<JsonObject?>> fetch_status,
		Func<Task> open_webui,
		Action? open_public,
		Action? open_territory,
		Func<Task> restart_host,
		Action open_logs,
		Func<Task> quit_app) {
		Avatar = avatar;
		PortLabel = $"127.0.0.1:{port}";
		FetchStatus = fetch_status;
		OpenWebUi = open_webui;
		OpenPublicUrl = open_public;
		OpenTerritory = open_territory;
		RestartHost = restart_host;
		OpenLogs = open_logs;
		QuitApp = quit_app;

		Icon = app_icon;
		Text = "御坂澪 · ProjectMio";
		FormBorderStyle = FormBorderStyle.None;
		ShowInTaskbar = false;
		TopMost = true;
		StartPosition = FormStartPosition.Manual;
		BackColor = MioTheme.Surface;
		Font = new Font("Microsoft YaHei UI", 9.5f);
		ClientSize = new Size(376, 360);
		DoubleBuffered = true;

		var header = new Panel { Dock = DockStyle.Top, Height = 82, Padding = new Padding(16, 14, 16, 12) };
		header.Paint += (_, e) => {
			using var brush = new LinearGradientBrush(header.ClientRectangle, MioTheme.SailorBlue, MioTheme.OceanDeep, 18f);
			e.Graphics.FillRectangle(brush, header.ClientRectangle);
			if (Avatar is not null) {
				MioTheme.DrawCircularImage(e.Graphics, Avatar, new Rectangle(16, 15, 50, 50), Color.FromArgb(215, 255, 255, 255), 2.2f);
			}
		};

		var title = new Label {
			Text = "御坂澪 · ProjectMio",
			ForeColor = Color.White,
			BackColor = Color.Transparent,
			Font = new Font("Microsoft YaHei UI", 11.5f, FontStyle.Bold),
			AutoSize = true,
			Location = new Point(78, 18)
		};
		Subtitle.Text = $"正在读取状态 · {PortLabel}";
		Subtitle.ForeColor = Color.FromArgb(224, 234, 255);
		Subtitle.BackColor = Color.Transparent;
		Subtitle.Font = new Font("Microsoft YaHei UI", 8.8f);
		Subtitle.AutoSize = true;
		Subtitle.Location = new Point(78, 44);

		var close = new Label {
			Text = "✕",
			ForeColor = Color.FromArgb(210, 224, 255),
			BackColor = Color.Transparent,
			Font = new Font("Microsoft YaHei UI", 10f),
			AutoSize = true,
			Cursor = Cursors.Hand,
			Location = new Point(ClientSize.Width - 32, 12)
		};
		close.Click += (_, _) => Hide();
		header.Controls.Add(title);
		header.Controls.Add(Subtitle);
		header.Controls.Add(close);

		var body = new Panel { Dock = DockStyle.Fill, Padding = new Padding(14, 12, 14, 12), BackColor = MioTheme.Surface };

		var info_card = CreateCard();
		info_card.Location = new Point(14, 12);
		info_card.Size = new Size(ClientSize.Width - 28, 66);
		EngineLine.Text = "模型内核：检测中…";
		EngineLine.ForeColor = MioTheme.Ink;
		EngineLine.Font = new Font("Microsoft YaHei UI", 9.2f, FontStyle.Bold);
		EngineLine.Location = new Point(12, 10);
		EngineLine.Size = new Size(info_card.Width - 24, 22);
		UsageLine.Text = "今日统计：—";
		UsageLine.ForeColor = MioTheme.InkMuted;
		UsageLine.Font = new Font("Microsoft YaHei UI", 8.6f);
		UsageLine.Location = new Point(12, 36);
		UsageLine.Size = new Size(info_card.Width - 24, 20);
		info_card.Controls.Add(EngineLine);
		info_card.Controls.Add(UsageLine);

		var ch_card = CreateCard();
		ch_card.Location = new Point(14, 88);
		ch_card.Size = new Size(ClientSize.Width - 28, 108);
		var ch_title = new Label {
			Text = "独立通道与网络插件",
			ForeColor = MioTheme.InkMuted,
			Font = new Font("Microsoft YaHei UI", 8.3f, FontStyle.Bold),
			Location = new Point(12, 8),
			AutoSize = true
		};
		ChannelsPanel.Location = new Point(10, 28);
		ChannelsPanel.Size = new Size(ch_card.Width - 20, 74);
		ChannelsPanel.FlowDirection = FlowDirection.TopDown;
		ChannelsPanel.WrapContents = false;
		ChannelsPanel.AutoScroll = true;
		ch_card.Controls.Add(ch_title);
		ch_card.Controls.Add(ChannelsPanel);

		var primary = CreateActionButton("打开本机 WebUI", true, async () => {
			Hide();
			await OpenWebUi();
		});
		primary.Location = new Point(14, 206);
		primary.Size = new Size(ClientSize.Width - 28, 36);

		var row = new FlowLayoutPanel {
			Location = new Point(12, 248),
			Size = new Size(ClientSize.Width - 24, 34),
			FlowDirection = FlowDirection.LeftToRight,
			WrapContents = false,
			BackColor = Color.Transparent
		};
		if (!string.IsNullOrWhiteSpace(public_url) && OpenPublicUrl is not null) {
			row.Controls.Add(CreateSmallButton("公网入口", () => { Hide(); OpenPublicUrl(); }));
		}
		if (!string.IsNullOrWhiteSpace(territory) && OpenTerritory is not null) {
			row.Controls.Add(CreateSmallButton("澪的领地", () => { Hide(); OpenTerritory(); }));
		}
		row.Controls.Add(CreateSmallButton("日志目录", () => { Hide(); OpenLogs(); }));
		row.Controls.Add(CreateSmallAsyncButton("重启宿主", async () => { Hide(); await RestartHost(); }));

		var quit = new LinkLabel {
			Text = "完整退出 ProjectMio",
			LinkColor = MioTheme.Danger,
			ActiveLinkColor = MioTheme.Danger,
			LinkBehavior = LinkBehavior.HoverUnderline,
			Font = ChannelFont,
			AutoSize = true,
			Location = new Point(ClientSize.Width - 134, 290)
		};
		quit.Click += async (_, _) => {
			Hide();
			await RunSafeAsync(QuitApp);
		};

		body.Controls.Add(info_card);
		body.Controls.Add(ch_card);
		body.Controls.Add(primary);
		body.Controls.Add(row);
		body.Controls.Add(quit);

		ClientSize = new Size(376, 82 + 318);
		Controls.Add(body);
		Controls.Add(header);

		Deactivate += (_, _) => Hide();
		Paint += (_, e) => {
			using var pen = new Pen(MioTheme.Line, 1.5f);
			e.Graphics.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);
		};
	}

	/// <summary>在屏幕右下角托盘附近切换弹窗显隐，并在打开时拉取最新运行状态。</summary>
	internal async Task ToggleNearTrayAsync() {
		if (Visible) {
			Hide();
			return;
		}
		Rectangle work = Screen.PrimaryScreen?.WorkingArea ?? new Rectangle(0, 0, 1280, 720);
		Location = new Point(work.Right - Width - 14, work.Bottom - Height - 14);
		Show();
		Activate();
		await RefreshStatusAsync();
	}

	private async Task RefreshStatusAsync() {
		if (Refreshing) {
			return;
		}
		Refreshing = true;
		try {
			Subtitle.Text = $"正在刷新 · {PortLabel}";
			JsonObject? status = await FetchStatus();
			if (IsDisposed) {
				return;
			}
			if (status is null) {
				Subtitle.Text = $"宿主启动中或未连接 · {PortLabel}";
				EngineLine.Text = "模型内核：等待宿主就绪…";
				UsageLine.Text = "提示：请稍等数秒或点击下方重启宿主";
				ClearChannels();
				return;
			}
			JsonObject? host = status["host"] as JsonObject;
			JsonObject? engine = status["engine"] as JsonObject;
			JsonObject? usage = status["usage_today"] as JsonObject;
			long uptime = (long?)host?["uptime_sec"] ?? 0;
			long mem = (long?)host?["memory_mib"] ?? 0;
			Subtitle.Text = $"运行中 · {PortLabel} · {FormatUptime(uptime)} · {mem} MiB";

			bool ready = (bool?)engine?["ready"] ?? false;
			string eng_name = engine?["name"]?.ToString() ?? "engine";
			string stage = engine?["stage"]?.ToString() ?? "idle";
			EngineLine.Text = $"模型内核：{eng_name} · {(ready ? "就绪" : "未就绪")} ({stage})";

			long chats = (long?)usage?["chat_calls"] ?? 0;
			long init_calls = (long?)usage?["initiative_calls"] ?? 0;
			long mem_calls = (long?)usage?["memory_consolidation_calls"] ?? 0;
			UsageLine.Text = $"今日对话 {chats} 次 · 自主 {init_calls} 次 · 记忆整理 {mem_calls} 次";

			ClearChannels();
			if (status["channels"] is JsonArray channels && channels.Count > 0) {
				foreach (JsonNode? item in channels) {
					if (item is not JsonObject ch) {
						continue;
					}
					string name = ch["display_name"]?.ToString() ?? ch["channel_id"]?.ToString() ?? "plugin";
					string state = ch["state"]?.ToString() ?? "offline";
					string detail = ch["detail"]?.ToString() ?? state;
					Color dot = state == "connected" ? MioTheme.Ok : state == "reconnecting" ? MioTheme.Warn : MioTheme.Mute;
					var line = new Label {
						Text = $"●  {name}：{detail}",
						ForeColor = dot == MioTheme.Ok ? MioTheme.Ink : MioTheme.InkMuted,
						Font = ChannelFont,
						AutoSize = false,
						Size = new Size(ChannelsPanel.Width - 16, 22),
						AutoEllipsis = true
					};
					ChannelsPanel.Controls.Add(line);
				}
			}
			else {
				ChannelsPanel.Controls.Add(new Label {
					Text = "当前仅运行 WebUI 核心，未挂载外部插件",
					ForeColor = MioTheme.InkMuted,
					Font = ChannelFont,
					AutoSize = true
				});
			}
		}
		finally {
			Refreshing = false;
		}
	}

	private void ClearChannels() {
		while (ChannelsPanel.Controls.Count > 0) {
			Control child = ChannelsPanel.Controls[0];
			ChannelsPanel.Controls.RemoveAt(0);
			child.Dispose();
		}
	}

	private static async Task RunSafeAsync(Func<Task> action) {
		try {
			await action();
		}
		catch {
			// TrayApplication.UiAsync already surfaces errors; never let async void crash the WinForms loop.
		}
	}

	private static Panel CreateCard() {
		var panel = new Panel { BackColor = MioTheme.Card };
		panel.Paint += (_, e) => {
			using var pen = new Pen(MioTheme.Line);
			e.Graphics.DrawRectangle(pen, 0, 0, panel.Width - 1, panel.Height - 1);
		};
		return panel;
	}

	private static Button CreateActionButton(string text, bool primary, Func<Task> on_click) {
		var btn = new Button {
			Text = text,
			FlatStyle = FlatStyle.Flat,
			BackColor = primary ? MioTheme.SailorBlue : MioTheme.Card,
			ForeColor = primary ? Color.White : MioTheme.Ink,
			Font = new Font("Microsoft YaHei UI", 9.5f, FontStyle.Bold),
			Cursor = Cursors.Hand
		};
		btn.FlatAppearance.BorderSize = primary ? 0 : 1;
		btn.FlatAppearance.BorderColor = MioTheme.Line;
		btn.FlatAppearance.MouseOverBackColor = primary ? MioTheme.OceanDeep : MioTheme.SkySoft;
		btn.Click += async (_, _) => await RunSafeAsync(on_click);
		return btn;
	}

	private Button CreateSmallButton(string text, Action on_click) {
		var btn = new Button {
			Text = text,
			FlatStyle = FlatStyle.Flat,
			BackColor = MioTheme.Card,
			ForeColor = MioTheme.Ink,
			Font = ChannelFont,
			Size = new Size(80, 28),
			Margin = new Padding(2, 2, 4, 2),
			Cursor = Cursors.Hand
		};
		btn.FlatAppearance.BorderSize = 1;
		btn.FlatAppearance.BorderColor = MioTheme.Line;
		btn.FlatAppearance.MouseOverBackColor = MioTheme.SkySoft;
		btn.Click += (_, _) => on_click();
		return btn;
	}

	private Button CreateSmallAsyncButton(string text, Func<Task> on_click) {
		var btn = new Button {
			Text = text,
			FlatStyle = FlatStyle.Flat,
			BackColor = MioTheme.Card,
			ForeColor = MioTheme.Ink,
			Font = ChannelFont,
			Size = new Size(80, 28),
			Margin = new Padding(2, 2, 4, 2),
			Cursor = Cursors.Hand
		};
		btn.FlatAppearance.BorderSize = 1;
		btn.FlatAppearance.BorderColor = MioTheme.Line;
		btn.FlatAppearance.MouseOverBackColor = MioTheme.SkySoft;
		btn.Click += async (_, _) => await RunSafeAsync(on_click);
		return btn;
	}

	protected override void Dispose(bool disposing) {
		if (disposing) {
			ClearChannels();
			ChannelFont.Dispose();
		}
		base.Dispose(disposing);
	}

	private static string FormatUptime(long seconds) {
		if (seconds < 60) {
			return $"{seconds}秒";
		}
		if (seconds < 3600) {
			return $"{seconds / 60}分";
		}
		return $"{seconds / 3600}时{(seconds % 3600) / 60}分";
	}
}
