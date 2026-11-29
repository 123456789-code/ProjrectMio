using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using Mio.Desktop.Services;
using TKCode.Arc;
using Button = TKCode.Arc.Button;

namespace Mio.Desktop.Views;

public sealed partial class MainWindow : Window {
	private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };

	private readonly HostConfigInfo HostConfig;
	private readonly DesktopSettings Settings;
	private readonly MioApiClient Api;
	private readonly MioSocketClient Socket;
	private readonly NotificationService Notifications;

	private readonly ObservableCollection<ConversationRow> Conversations = [];
	private readonly ObservableCollection<ChatMessage> ThreadMessages = [];
	private readonly ObservableCollection<ChatParticipant> Participants = [];
	private readonly Dictionary<string, MioMessage> RawMessagesById = new(StringComparer.Ordinal);
	private readonly Dictionary<string, string> AttachmentLocalPaths = new(StringComparer.Ordinal);
	private readonly Dictionary<string, PendingSendRecord> FailedSendsById = new(StringComparer.Ordinal);

	private string CurrentConversationId = "conv:owner";
	private string? CurrentNextCursor;
	private bool CurrentHasMore;
	private string? CurrentSearchQuery;
	private string? LatestTraceId;
	private int PendingApprovalsCount;
	private bool InitializingSettingsUi;
	private bool AllowRealClose;

	public MainWindow() {
		InitializeComponent();
		HostConfig = new HostConfigInfo { ConfigPath = string.Empty, StateDirectory = string.Empty, Port = 18765 };
		Settings = new DesktopSettings();
		Api = new MioApiClient(HostConfig);
		Socket = new MioSocketClient(Api);
		Notifications = new NotificationService(Settings);
	}

	public MainWindow(
		HostConfigInfo hostConfig,
		DesktopSettings settings,
		MioApiClient api,
		MioSocketClient socket,
		NotificationService notifications) {
		InitializeComponent();
		HostConfig = hostConfig;
		Settings = settings;
		Api = api;
		Socket = socket;
		Notifications = notifications;

		SetupChatThread();
		SetupSettingsUi();
		ConversationList.ItemsSource = Conversations;
		SidebarBorder.IsVisible = Settings.SidebarOpen;
		Topmost = Settings.AlwaysOnTop;
		PinTopButton.IsChecked = Settings.AlwaysOnTop;

		WireSocketEvents();
		KeyDown += OnWindowKeyDown;
		Closing += OnWindowClosing;

		_ = InitializeConnectionAsync();
	}

	public void RequestRealClose() {
		AllowRealClose = true;
		Close();
	}

	public void BringToFront(string? targetConversationId = null, string? openDrawer = null) {
		Show();
		if (WindowState == WindowState.Minimized) {
			WindowState = WindowState.Normal;
		}
		Activate();

		if (!string.IsNullOrWhiteSpace(targetConversationId) && targetConversationId != CurrentConversationId) {
			ConversationRow? row = Conversations.FirstOrDefault(c => c.ConversationId == targetConversationId);
			if (row is not null) {
				ConversationList.SelectedItem = row;
			}
		}

		if (openDrawer == "approvals") {
			OpenDrawer("approvals");
		}
		else if (openDrawer == "status") {
			OpenDrawer("status");
		}
		else if (openDrawer == "settings") {
			OpenDrawer("settings");
		}
	}

	private void SetupChatThread() {
		Participants.Add(new ChatParticipant("owner", "我"));
		Participants.Add(new ChatParticipant("mio", "御坂澪", "avares://Mio.Desktop/Assets/mio-avatar.jpg"));

		ChatThreadControl.CurrentUserId = "owner";
		ChatThreadControl.Participants = Participants;
		ChatThreadControl.ItemsSource = ThreadMessages;
		ChatThreadControl.Labels = new ChatThreadLabels {
			Send = "发送",
			Attach = "添加附件",
			Attachments = "待发附件",
			RemoveFile = static name => $"移除 {name}",
			Sending = "发送中…",
			Sent = "已发送",
			Delivered = "已送达",
			Read = "已读",
			Failed = "发送失败",
			Retry = "重试",
			Today = "今天",
			Yesterday = "昨天",
			Typing = static names => names.Count == 1 ? $"{names[0]} 正在思考…" : "正在思考…",
			NewMessages = static count => $"{count} 条新消息",
			JumpToLatest = "回到底部",
			UnknownAuthor = "成员"
		};

		ChatThreadControl.SendRequested += OnChatSendRequested;
		ChatThreadControl.RetryRequested += OnChatRetryRequested;
		ChatThreadControl.AttachmentClicked += OnChatAttachmentClicked;
	}

	private void SetupSettingsUi() {
		InitializingSettingsUi = true;
		try {
			// Sync with actual Windows registry state so UI never lies.
			AutoStartMode currentAutoStart = AutoStartManager.ReadCurrentMode();
			Settings.AutoStart = currentAutoStart;
			AutoStartOffRadio.IsChecked = currentAutoStart == AutoStartMode.Off;
			AutoStartSilentRadio.IsChecked = currentAutoStart == AutoStartMode.Silent;
			AutoStartShowRadio.IsChecked = currentAutoStart == AutoStartMode.ShowWindow;
			AutoStartHintText.Text = GetAutoStartDescription(currentAutoStart);

			NotificationsEnabledCheck.IsChecked = Settings.NotificationsEnabled;
			NotificationSoundCheck.IsChecked = Settings.NotificationSoundEnabled;

			SelectComboByTag(AppearanceCombo, Settings.Appearance);
			SelectComboByTag(AccentCombo, Settings.Accent);
		}
		finally {
			InitializingSettingsUi = false;
		}
	}

	private static void SelectComboByTag(ComboBox combo, string tag) {
		for (int i = 0; i < combo.Items.Count; i++) {
			if (combo.Items[i] is ComboBoxItem item && string.Equals(item.Tag?.ToString(), tag, StringComparison.OrdinalIgnoreCase)) {
				combo.SelectedIndex = i;
				return;
			}
		}
		combo.SelectedIndex = 0;
	}

	private void WireSocketEvents() {
		Socket.ConnectionStateChanged += state => Dispatcher.UIThread.Post(() => UpdateConnectionState(state));
		Socket.Reconnected += () => Dispatcher.UIThread.Post(() => _ = SyncAllFromHostAsync());
		Socket.EnvelopeReceived += envelope => Dispatcher.UIThread.Post(() => HandleWsEnvelope(envelope));
	}

	private async Task InitializeConnectionAsync() {
		bool online = await Api.ProbeHostAsync();
		if (!online) {
			OfflineBanner.IsVisible = true;
			MioStateText.Text = "未连接";
			SidebarConnectionText.Text = $"等待 :{HostConfig.Port}";
		}
		Socket.Start();
		if (online) {
			await SyncAllFromHostAsync();
		}
	}

	private async Task SyncAllFromHostAsync() {
		try {
			bool authed = await Api.EnsureAuthenticatedAsync();
			if (!authed) {
				OfflineBanner.IsVisible = true;
				return;
			}
			OfflineBanner.IsVisible = false;
			await LoadConversationsAsync();
			await LoadMessagesAsync(CurrentConversationId, reset: true);
			await RefreshApprovalsAsync();
		}
		catch (Exception ex) {
			OfflineBanner.IsVisible = true;
			OfflineBannerText.Text = $"连接本机服务端失败：{ex.Message}";
		}
	}

	private void UpdateConnectionState(SocketConnectionState state) {
		switch (state) {
			case SocketConnectionState.Connected:
				OfflineBanner.IsVisible = false;
				SidebarConnectionText.Text = $"已连接 :{HostConfig.Port}";
				if (MioStateText.Text is "连接中…" or "未连接" or "重连中…") {
					MioStateText.Text = "在线";
				}
				break;
			case SocketConnectionState.Connecting:
				SidebarConnectionText.Text = "正在连接…";
				MioStateText.Text = "连接中…";
				break;
			case SocketConnectionState.Reconnecting:
				OfflineBanner.IsVisible = true;
				SidebarConnectionText.Text = "正在重连…";
				MioStateText.Text = "重连中…";
				break;
			case SocketConnectionState.Disconnected:
				OfflineBanner.IsVisible = true;
				SidebarConnectionText.Text = "未连接";
				MioStateText.Text = "未连接";
				break;
		}
	}

	private async Task LoadConversationsAsync() {
		List<ConversationItem> items = await Api.GetConversationsAsync();
		Conversations.Clear();
		foreach (ConversationItem item in items) {
			Conversations.Add(ConversationRow.From(item));
		}

		ConversationRow? selected = Conversations.FirstOrDefault(c => c.ConversationId == CurrentConversationId)
			?? Conversations.FirstOrDefault();
		if (selected is not null) {
			CurrentConversationId = selected.ConversationId;
			ConversationList.SelectedItem = selected;
			CurrentConversationTitle.Text = selected.Title;
			ChatThreadControl.IsComposerVisible = selected.CanSend;
			UpdateMioStateBadge(selected.MioState, null);
		}
	}

	private async Task LoadMessagesAsync(string conversationId, bool reset, string? before = null) {
		MessagePageResponse page = await Api.GetMessagesAsync(conversationId, before: before, limit: 50, query: CurrentSearchQuery);
		CurrentNextCursor = page.NextCursor;
		CurrentHasMore = page.HasMore;
		LoadOlderButton.IsVisible = page.HasMore;

		if (reset) {
			ThreadMessages.Clear();
			RawMessagesById.Clear();
			foreach (MioMessage msg in page.Items) {
				await AppendOrUpdateMessageAsync(msg, insertAtTop: false);
			}
			ChatThreadControl.ScrollToBottom(smooth: false);
		}
		else {
			for (int i = page.Items.Count - 1; i >= 0; i--) {
				await AppendOrUpdateMessageAsync(page.Items[i], insertAtTop: true);
			}
		}
	}

	private async Task AppendOrUpdateMessageAsync(MioMessage msg, bool insertAtTop) {
		RawMessagesById[msg.MessageId] = msg;
		if (!string.IsNullOrWhiteSpace(msg.TraceId)) {
			LatestTraceId = msg.TraceId;
		}

		string authorId = ResolveAuthorId(msg);
		EnsureParticipant(authorId, msg.SenderDisplayName);

		List<ChatAttachment> attachments = [];
		foreach (MioAttachment att in msg.Attachments) {
			string? localPath = null;
			if (att.Kind == "image" && att.BlobAvailable) {
				localPath = await Api.EnsureAttachmentCachedAsync(att);
			}
			if (!string.IsNullOrWhiteSpace(localPath)) {
				AttachmentLocalPaths[att.AttachmentId] = localPath;
			}
			attachments.Add(new ChatAttachment(
				att.AttachmentId,
				att.OriginalName,
				att.Kind == "image" ? ChatAttachmentKind.Image : ChatAttachmentKind.File,
				!string.IsNullOrWhiteSpace(localPath) ? new Uri(localPath).AbsoluteUri : null) {
				Size = att.SizeBytes,
				Alt = att.OriginalName
			});
		}

		string displayText = FormatMessageText(msg);

		// Deduplicate by message_id or client_msg_id (optimistic send replacement).
		ChatMessage? existing = ThreadMessages.FirstOrDefault(m =>
			m.Id == msg.MessageId || (!string.IsNullOrWhiteSpace(msg.ClientMsgId) && m.Id == msg.ClientMsgId));
		if (existing is not null) {
			existing.Id = msg.MessageId;
			existing.Text = displayText;
			existing.Status = MapStatus(msg);
			existing.Attachments = attachments.Count > 0 ? attachments : null;
			return;
		}

		var chatMsg = new ChatMessage(msg.MessageId, authorId, displayText, msg.CreatedAt.ToLocalTime()) {
			Status = authorId == "owner" ? MapStatus(msg) : null,
			Attachments = attachments.Count > 0 ? attachments : null
		};

		if (insertAtTop) {
			ThreadMessages.Insert(0, chatMsg);
		}
		else {
			ThreadMessages.Add(chatMsg);
		}
	}

	private static string ResolveAuthorId(MioMessage msg) {
		if (string.Equals(msg.SenderKind, "mio", StringComparison.OrdinalIgnoreCase)
			|| string.Equals(msg.SenderKind, "assistant", StringComparison.OrdinalIgnoreCase)) {
			return "mio";
		}
		if (string.Equals(msg.SenderKind, "person", StringComparison.OrdinalIgnoreCase)) {
			// In conv:owner, owner's own messages appear on the right.
			return string.IsNullOrWhiteSpace(msg.SenderPersonId) ? "owner" : "owner";
		}
		return msg.SenderPersonId ?? msg.SenderKind;
	}

	private void EnsureParticipant(string id, string displayName) {
		if (Participants.Any(p => p.Id == id)) {
			return;
		}
		string name = string.IsNullOrWhiteSpace(displayName) ? id : displayName;
		Participants.Add(new ChatParticipant(id, name));
	}

	private static string FormatMessageText(MioMessage msg) {
		string text = msg.ContentText ?? string.Empty;
		if (!string.IsNullOrWhiteSpace(msg.SourceChannel)
			&& !string.Equals(msg.SourceChannel, "web", StringComparison.OrdinalIgnoreCase)
			&& !string.Equals(msg.SourceChannel, "unified", StringComparison.OrdinalIgnoreCase)) {
			string ch = msg.SourceChannel.ToUpperInvariant();
			if (!string.IsNullOrWhiteSpace(text)) {
				text = $"{text}\n\n`来自 {ch}`";
			}
		}
		return text;
	}

	private static ChatMessageStatus MapStatus(MioMessage msg) {
		if (msg.Deliveries.Any(d => string.Equals(d.Status, "failed", StringComparison.OrdinalIgnoreCase))) {
			return ChatMessageStatus.Failed;
		}
		return msg.Status.ToLowerInvariant() switch {
			"sending" or "queued" => ChatMessageStatus.Sending,
			"failed" => ChatMessageStatus.Failed,
			"delivered" => ChatMessageStatus.Delivered,
			"read" => ChatMessageStatus.Read,
			_ => ChatMessageStatus.Sent
		};
	}

	private async void OnChatSendRequested(object? sender, ChatSendEventArgs e) {
		string text = e.Draft.Text?.Trim() ?? string.Empty;
		List<string> filePaths = [];
		foreach (var storageFile in e.Draft.Files) {
			string? localPath = storageFile.Path.IsFile ? storageFile.Path.LocalPath : null;
			if (!string.IsNullOrWhiteSpace(localPath) && File.Exists(localPath)) {
				filePaths.Add(localPath);
			}
		}

		if (string.IsNullOrWhiteSpace(text) && filePaths.Count == 0) {
			return;
		}

		await SendUserMessageAsync(text, filePaths, existingClientMsgId: null);
	}

	private async Task SendUserMessageAsync(string text, IReadOnlyList<string> filePaths, string? existingClientMsgId) {
		string clientMsgId = existingClientMsgId ?? Guid.NewGuid().ToString();
		ChatMessage? optimistic = ThreadMessages.FirstOrDefault(m => m.Id == clientMsgId);
		if (optimistic is null) {
			List<ChatAttachment> previewAtts = filePaths.Select((p, idx) => {
				string ext = Path.GetExtension(p).ToLowerInvariant();
				bool isImg = ext is ".png" or ".jpg" or ".jpeg" or ".webp" or ".gif";
				return new ChatAttachment($"local-{idx}", Path.GetFileName(p), isImg ? ChatAttachmentKind.Image : ChatAttachmentKind.File, isImg ? new Uri(p).AbsoluteUri : null);
			}).ToList();

			optimistic = new ChatMessage(clientMsgId, "owner", text, DateTimeOffset.Now) {
				Status = ChatMessageStatus.Sending,
				Attachments = previewAtts.Count > 0 ? previewAtts : null
			};
			ThreadMessages.Add(optimistic);
			ChatThreadControl.ScrollToBottom();
		}
		else {
			optimistic.Status = ChatMessageStatus.Sending;
		}

		try {
			MioMessage? created = await Api.SendMessageAsync(CurrentConversationId, clientMsgId, text, null, filePaths);
			FailedSendsById.Remove(clientMsgId);
			if (created is not null) {
				await AppendOrUpdateMessageAsync(created, insertAtTop: false);
			}
			else {
				optimistic.Status = ChatMessageStatus.Sent;
			}
		}
		catch (Exception ex) {
			optimistic.Status = ChatMessageStatus.Failed;
			FailedSendsById[clientMsgId] = new PendingSendRecord(text, filePaths.ToList());
			ShowFooterNotice($"发送失败：{ex.Message}");
		}
	}

	private async void OnChatRetryRequested(object? sender, ChatRetryEventArgs e) {
		if (FailedSendsById.TryGetValue(e.Message.Id, out PendingSendRecord? pending)) {
			await SendUserMessageAsync(pending.Text, pending.FilePaths, e.Message.Id);
			return;
		}
		if (RawMessagesById.TryGetValue(e.Message.Id, out MioMessage? raw)) {
			MioDelivery? failedDel = raw.Deliveries.FirstOrDefault(d => string.Equals(d.Status, "failed", StringComparison.OrdinalIgnoreCase));
			if (failedDel is not null) {
				bool ok = await Api.RetryDeliveryAsync(failedDel.DeliveryId);
				ShowFooterNotice(ok ? "已重新提交投递。" : "重试投递失败。");
			}
		}
	}

	private async void OnChatAttachmentClicked(object? sender, ChatAttachmentEventArgs e) {
		string? localPath = null;
		if (AttachmentLocalPaths.TryGetValue(e.Attachment.Id, out string? cached) && File.Exists(cached)) {
			localPath = cached;
		}
		else if (!string.IsNullOrWhiteSpace(e.Attachment.Url) && Uri.TryCreate(e.Attachment.Url, UriKind.Absolute, out Uri? uri) && uri.IsFile) {
			localPath = uri.LocalPath;
		}
		else {
			MioAttachment? rawAtt = RawMessagesById.Values
				.SelectMany(m => m.Attachments)
				.FirstOrDefault(a => a.AttachmentId == e.Attachment.Id);
			if (rawAtt is not null) {
				localPath = await Api.EnsureAttachmentCachedAsync(rawAtt);
				if (!string.IsNullOrWhiteSpace(localPath)) {
					AttachmentLocalPaths[rawAtt.AttachmentId] = localPath;
				}
			}
		}

		if (string.IsNullOrWhiteSpace(localPath) || !File.Exists(localPath)) {
			ShowFooterNotice("无法打开附件：原文件可能已被清理或下载失败。");
			return;
		}

		if (e.Attachment.Kind == ChatAttachmentKind.Image) {
			var lightbox = new ImageLightboxWindow(e.Attachment.Name, localPath);
			await lightbox.ShowDialog(this);
		}
		else {
			MioApiClient.OpenExternal(localPath);
		}
	}

	private void HandleWsEnvelope(WsEnvelope envelope) {
		JsonNode? data = envelope.Data;
		switch (envelope.Event) {
			case "hello":
				int unreadApprovals = data?["unread_approvals"]?.GetValue<int>() ?? 0;
				UpdateApprovalCount(unreadApprovals);
				break;

			case "message.created":
				HandleWsMessageCreated(data);
				break;

			case "message.updated":
				HandleWsMessageUpdated(data);
				break;

			case "mio.status":
				HandleWsMioStatus(data);
				break;

			case "mio.unsent":
				string preview = data?["preview"]?.ToString() ?? "澪有一段思考未对外发送。";
				string? unsentTrace = data?["trace_id"]?.ToString();
				if (!string.IsNullOrWhiteSpace(unsentTrace)) {
					LatestTraceId = unsentTrace;
				}
				ShowFooterNotice($"[未发送思考] {preview}");
				break;

			case "approval.requested":
				HandleWsApprovalRequested(data);
				break;

			case "approval.resolved":
				_ = RefreshApprovalsAsync();
				break;

			case "auto_approval.updated":
				_ = RefreshApprovalsAsync();
				break;

			case "channel.status":
				if (StatusPanel.IsVisible) {
					_ = RefreshStatusPanelAsync();
				}
				break;
		}
	}

	private void HandleWsMessageCreated(JsonNode? data) {
		string? convId = data?["conversation_id"]?.ToString();
		MioMessage? msg = data?["message"]?.Deserialize<MioMessage>(JsonOptions);
		if (msg is null) {
			return;
		}
		convId ??= msg.ConversationId;

		// Update sidebar preview immediately.
		ConversationRow? row = Conversations.FirstOrDefault(c => c.ConversationId == convId);
		if (row is not null) {
			row.UpdatePreview(msg.ContentText ?? "[附件]", msg.CreatedAt);
		}

		if (convId == CurrentConversationId) {
			_ = AppendOrUpdateMessageAsync(msg, insertAtTop: false).ContinueWith(_ =>
				Dispatcher.UIThread.Post(() => ChatThreadControl.ScrollToBottom()));
		}

		// Trigger desktop notification when Mio sends a message and user isn't actively looking at this window!
		bool isFromMio = string.Equals(msg.SenderKind, "mio", StringComparison.OrdinalIgnoreCase)
			|| string.Equals(msg.SenderKind, "assistant", StringComparison.OrdinalIgnoreCase);
		bool windowNeedsAlert = !IsVisible || WindowState == WindowState.Minimized || !IsActive || convId != CurrentConversationId;
		if (isFromMio && windowNeedsAlert) {
			string title = string.IsNullOrWhiteSpace(msg.SenderDisplayName) ? "御坂澪" : msg.SenderDisplayName;
			string body = !string.IsNullOrWhiteSpace(msg.ContentText)
				? msg.ContentText
				: $"[发送了 {msg.Attachments.Count} 个附件]";
			Notifications.Show(
				title,
				body,
				"点击打开对话窗口回复澪",
				() => BringToFront(convId));
		}
	}

	private void HandleWsMessageUpdated(JsonNode? data) {
		string? msgId = data?["message_id"]?.ToString();
		string? status = data?["status"]?.ToString();
		if (string.IsNullOrWhiteSpace(msgId)) {
			return;
		}
		ChatMessage? existing = ThreadMessages.FirstOrDefault(m => m.Id == msgId);
		if (existing is not null && !string.IsNullOrWhiteSpace(status)) {
			existing.Status = status.ToLowerInvariant() switch {
				"failed" => ChatMessageStatus.Failed,
				"delivered" => ChatMessageStatus.Delivered,
				"read" => ChatMessageStatus.Read,
				_ => ChatMessageStatus.Sent
			};
		}
	}

	private void HandleWsMioStatus(JsonNode? data) {
		string? convId = data?["conversation_id"]?.ToString();
		string state = data?["state"]?.ToString() ?? "idle";
		string? detail = data?["detail"]?.ToString();
		string? traceId = data?["trace_id"]?.ToString();
		if (!string.IsNullOrWhiteSpace(traceId)) {
			LatestTraceId = traceId;
		}

		if (string.IsNullOrWhiteSpace(convId) || convId == CurrentConversationId) {
			UpdateMioStateBadge(state, detail);
		}
	}

	private void UpdateMioStateBadge(string state, string? detail) {
		MioStateText.Text = state.ToLowerInvariant() switch {
			"thinking" => "正在思考…",
			"tool_running" => "正在执行工具…",
			"waiting_approval" => "等待审批",
			"offline" => "离线",
			_ => "在线"
		};

		bool isBusy = state is "thinking" or "tool_running" or "waiting_approval";
		ChatThreadControl.TypingParticipantIds = isBusy ? ["mio"] : [];

		if (isBusy && !string.IsNullOrWhiteSpace(detail)) {
			ShowFooterNotice(detail);
		}
		else if (!isBusy && FooterStatusText.Text is not null && !FooterStatusText.Text.StartsWith("[未发送思考]", StringComparison.Ordinal)) {
			FooterStatusBar.IsVisible = false;
		}
	}

	private void HandleWsApprovalRequested(JsonNode? data) {
		ApprovalItem? item = data?.Deserialize<ApprovalItem>(JsonOptions);
		_ = RefreshApprovalsAsync();

		string toolName = item?.ToolName ?? "高权工具";
		string reason = item?.Reason ?? item?.ScopeSummary ?? "需要你的权限确认";
		Notifications.Show(
			$"权限审批请求 · {toolName}",
			reason,
			"点击立即在桌面端处理审批",
			() => BringToFront(openDrawer: "approvals"));
	}

	private void UpdateApprovalCount(int count) {
		PendingApprovalsCount = count;
		ApprovalsButton.Content = count > 0 ? $"审批 ({count})" : "审批";
		ApprovalBanner.IsVisible = count > 0;
		ApprovalBannerText.Text = $"澪有 {count} 项工具调用正在等待你的审批";
	}

	private async Task RefreshApprovalsAsync() {
		ApprovalsResponse resp = await Api.GetApprovalsAsync();
		UpdateApprovalCount(resp.Items.Count);

		if (resp.ActiveAutoWindow is not null) {
			AutoWindowStatusText.Text = $"已开启（至 {resp.ActiveAutoWindow.ExpiresAt.ToLocalTime():HH:mm}）· {resp.ActiveAutoWindow.Reason}";
			RevokeAutoWindowBtn.IsVisible = true;
		}
		else {
			AutoWindowStatusText.Text = "当前未开启限时自动批准";
			RevokeAutoWindowBtn.IsVisible = false;
		}

		ApprovalsListPanel.Children.Clear();
		NoApprovalsText.IsVisible = resp.Items.Count == 0;
		foreach (ApprovalItem item in resp.Items) {
			ApprovalsListPanel.Children.Add(BuildApprovalCard(item));
		}
	}

	private Control BuildApprovalCard(ApprovalItem item) {
		var approveBtn = new Button { Content = "批准", Padding = new Thickness(12, 5) };
		var denyBtn = new Button { Content = "拒绝", Padding = new Thickness(12, 5) };
		approveBtn.Click += async (_, _) => {
			approveBtn.IsEnabled = false;
			denyBtn.IsEnabled = false;
			await Api.ResolveApprovalAsync(item.ApprovalId, "approve");
			await RefreshApprovalsAsync();
		};
		denyBtn.Click += async (_, _) => {
			approveBtn.IsEnabled = false;
			denyBtn.IsEnabled = false;
			await Api.ResolveApprovalAsync(item.ApprovalId, "deny");
			await RefreshApprovalsAsync();
		};

		var stack = new StackPanel { Spacing = 6 };
		stack.Children.Add(new TextBlock { Text = item.ToolName, FontWeight = FontWeight.SemiBold, FontSize = 13 });
		if (!string.IsNullOrWhiteSpace(item.ScopeSummary)) {
			stack.Children.Add(new TextBlock { Text = item.ScopeSummary, FontSize = 11.5, Opacity = 0.72, TextWrapping = TextWrapping.Wrap });
		}
		if (!string.IsNullOrWhiteSpace(item.Reason)) {
			stack.Children.Add(new TextBlock { Text = item.Reason, FontSize = 12, TextWrapping = TextWrapping.Wrap });
		}
		if (item.Arguments is not null) {
			stack.Children.Add(new Border {
				Padding = new Thickness(8, 6),
				CornerRadius = new CornerRadius(6),
				Background = new SolidColorBrush(Color.Parse("#14888888")),
				Child = new TextBlock {
					Text = item.Arguments.ToJsonString(new JsonSerializerOptions { WriteIndented = true }),
					FontFamily = new FontFamily("Consolas, Cascadia Mono, monospace"),
					FontSize = 11,
					TextWrapping = TextWrapping.Wrap
				}
			});
		}
		var actions = new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 8 };
		actions.Children.Add(approveBtn);
		actions.Children.Add(denyBtn);
		stack.Children.Add(actions);

		return new Border {
			Padding = new Thickness(10),
			CornerRadius = new CornerRadius(10),
			BorderThickness = new Thickness(1),
			BorderBrush = new SolidColorBrush(Color.Parse("#44888888")),
			Child = stack
		};
	}

	private async Task RefreshStatusPanelAsync() {
		HostStatusResponse? status = await Api.GetStatusAsync();
		if (status is null) {
			StatusHostSummaryText.Text = "无法获取宿主状态，请确认 Mio.Host 正在运行。";
			StatusUsageSummaryText.Text = string.Empty;
			ChannelsListPanel.Children.Clear();
			return;
		}

		string uptime = status.Host is not null ? TimeSpan.FromSeconds(status.Host.UptimeSec).ToString(@"hh\:mm\:ss") : "-";
		string engineState = status.Engine is { Ready: true } ? $"就绪 ({status.Engine.Name} · {status.Engine.Stage})" : "未就绪";
		StatusHostSummaryText.Text = $"内核：{engineState}\n运行时长：{uptime} · 内存：{status.Host?.MemoryMib:F0} MiB";

		if (status.UsageToday is not null) {
			StatusUsageSummaryText.Text = $"今日对话：{status.UsageToday.ChatCalls} · 记忆整理：{status.UsageToday.MemoryConsolidationCalls} · 自主唤醒：{status.UsageToday.InitiativeCalls}";
		}

		ChannelsListPanel.Children.Clear();
		foreach (ChannelStatusItem ch in status.Channels) {
			var toggleBtn = new Button { Content = ch.Enabled ? "停用" : "启用", FontSize = 11.5, Padding = new Thickness(8, 3) };
			var reconnectBtn = new Button { Content = "重连", FontSize = 11.5, Padding = new Thickness(8, 3) };
			toggleBtn.Click += async (_, _) => {
				await Api.ToggleChannelAsync(ch.ChannelId, !ch.Enabled);
				await RefreshStatusPanelAsync();
			};
			reconnectBtn.Click += async (_, _) => {
				await Api.ReconnectChannelAsync(ch.ChannelId);
				await RefreshStatusPanelAsync();
			};

			var row = new StackPanel { Spacing = 4 };
			row.Children.Add(new TextBlock { Text = $"{ch.DisplayName} ({ch.State})", FontWeight = FontWeight.SemiBold, FontSize = 12.5 });
			if (!string.IsNullOrWhiteSpace(ch.Detail)) {
				row.Children.Add(new TextBlock { Text = ch.Detail, FontSize = 11.5, Opacity = 0.72, TextWrapping = TextWrapping.Wrap });
			}
			var btnRow = new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 6 };
			btnRow.Children.Add(toggleBtn);
			btnRow.Children.Add(reconnectBtn);
			row.Children.Add(btnRow);

			ChannelsListPanel.Children.Add(new Border {
				Padding = new Thickness(10),
				CornerRadius = new CornerRadius(10),
				BorderThickness = new Thickness(1),
				BorderBrush = new SolidColorBrush(Color.Parse("#33888888")),
				Child = row
			});
		}
	}

	private async Task LoadTraceDrawerAsync(string? traceId) {
		TraceDetailsPanel.Children.Clear();
		if (string.IsNullOrWhiteSpace(traceId)) {
			TraceSummaryText.Text = "当前会话还没有可查看的 Trace，发送一条消息让澪回复后再试。";
			return;
		}
		TraceSummaryText.Text = $"正在加载 Trace {traceId}…";
		TraceDetail? trace = await Api.GetTraceAsync(traceId);
		if (trace is null) {
			TraceSummaryText.Text = "未找到该 Trace 记录。";
			return;
		}

		string duration = trace.CompletedAt.HasValue
			? $"{(trace.CompletedAt.Value - trace.StartedAt).TotalSeconds:F1}s"
			: "进行中";
		TraceSummaryText.Text = $"引擎：{trace.EngineName} · 触发：{trace.TriggerKind} · 耗时：{duration} · 结束：{trace.StopReason ?? "-"}";

		if (trace.InjectedMemories.Count > 0) {
			TraceDetailsPanel.Children.Add(new TextBlock { Text = $"注入记忆 ({trace.InjectedMemories.Count})", FontWeight = FontWeight.SemiBold, FontSize = 12.5 });
			foreach (InjectedMemoryItem mem in trace.InjectedMemories) {
				TraceDetailsPanel.Children.Add(new Border {
					Padding = new Thickness(8),
					CornerRadius = new CornerRadius(8),
					BorderThickness = new Thickness(1),
					BorderBrush = new SolidColorBrush(Color.Parse("#33888888")),
					Child = new TextBlock { Text = $"[{mem.Layer}/{mem.RenderedTier}] {mem.Title}\n{mem.RenderedText}", FontSize = 11.5, TextWrapping = TextWrapping.Wrap }
				});
			}
		}

		if (trace.ToolCalls.Count > 0) {
			TraceDetailsPanel.Children.Add(new TextBlock { Text = $"工具调用 ({trace.ToolCalls.Count})", FontWeight = FontWeight.SemiBold, FontSize = 12.5 });
			foreach (TraceToolCallItem tc in trace.ToolCalls) {
				TraceDetailsPanel.Children.Add(new Border {
					Padding = new Thickness(8),
					CornerRadius = new CornerRadius(8),
					BorderThickness = new Thickness(1),
					BorderBrush = new SolidColorBrush(Color.Parse("#33888888")),
					Child = new TextBlock { Text = $"{tc.ToolName} ({tc.DurationMs} ms)\n{tc.Arguments?.ToJsonString() ?? "{}"}", FontSize = 11.5, TextWrapping = TextWrapping.Wrap }
				});
			}
		}
	}

	private void OpenDrawer(string mode) {
		ApprovalsPanel.IsVisible = mode == "approvals";
		StatusPanel.IsVisible = mode == "status";
		SettingsPanel.IsVisible = mode == "settings";
		TracePanel.IsVisible = mode == "trace";
		RightDrawerBorder.IsVisible = true;

		DrawerTitleText.Text = mode switch {
			"approvals" => "权限审批中心",
			"status" => "运行状态与通道",
			"settings" => "桌面端设置",
			"trace" => "本轮思考 Trace 速览",
			_ => "面板"
		};

		if (mode == "approvals") {
			_ = RefreshApprovalsAsync();
		}
		else if (mode == "status") {
			_ = RefreshStatusPanelAsync();
		}
		else if (mode == "trace") {
			_ = LoadTraceDrawerAsync(LatestTraceId);
		}
	}

	private void ShowFooterNotice(string text) {
		FooterStatusText.Text = text;
		FooterStatusBar.IsVisible = true;
	}

	private async void OnWindowKeyDown(object? sender, KeyEventArgs e) {
		if (e.KeyModifiers.HasFlag(KeyModifiers.Control) && e.Key == Key.V) {
			await TryPasteClipboardImageAsync(silentIfNoImage: true);
		}
	}

	private async void OnPasteClipboardImageClicked(object? sender, RoutedEventArgs e) {
		await TryPasteClipboardImageAsync(silentIfNoImage: false);
	}

	private async Task TryPasteClipboardImageAsync(bool silentIfNoImage) {
		try {
			var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
			if (clipboard is null) {
				return;
			}
			// Try standard PNG/Bitmap formats from Windows clipboard.
			string[] imageFormats = ["PNG", "image/png", "image/jpeg", "Bitmap"];
			foreach (string fmt in imageFormats) {
				object? raw = await clipboard.TryGetDataAsync();
				_ = raw;
				break;
			}
			// Fallback via PowerShell clipboard image check only when user explicitly clicks paste image button.
			if (!silentIfNoImage) {
				string tempPng = Path.Combine(Path.GetTempPath(), $"mio-paste-{Guid.NewGuid():N}.png");
				var psi = new ProcessStartInfo("powershell", $"-NoProfile -STA -Command \"Add-Type -AssemblyName System.Windows.Forms; if ([System.Windows.Forms.Clipboard]::ContainsImage()) {{ [System.Windows.Forms.Clipboard]::GetImage().Save('{tempPng}', [System.Drawing.Imaging.ImageFormat]::Png); Write-Output 'OK' }}\"") {
					UseShellExecute = false,
					CreateNoWindow = true,
					RedirectStandardOutput = true
				};
				using Process? proc = Process.Start(psi);
				string output = proc is not null ? await proc.StandardOutput.ReadToEndAsync() : string.Empty;
				if (proc is not null) {
					await proc.WaitForExitAsync();
				}
				if (output.Contains("OK", StringComparison.Ordinal) && File.Exists(tempPng)) {
					await SendUserMessageAsync(string.Empty, [tempPng], null);
					ShowFooterNotice("已发送剪贴板截图。");
				}
				else {
					ShowFooterNotice("剪贴板里当前没有图片。");
				}
			}
		}
		catch (Exception ex) {
			if (!silentIfNoImage) {
				ShowFooterNotice($"读取剪贴板图片失败：{ex.Message}");
			}
		}
	}

	private void OnWindowClosing(object? sender, WindowClosingEventArgs e) {
		if (!AllowRealClose) {
			e.Cancel = true;
			Hide();
		}
	}

	private void OnToggleSidebarClicked(object? sender, RoutedEventArgs e) {
		SidebarBorder.IsVisible = !SidebarBorder.IsVisible;
		Settings.SidebarOpen = SidebarBorder.IsVisible;
		Settings.Save();
	}

	private async void OnRefreshConversationsClicked(object? sender, RoutedEventArgs e) => await SyncAllFromHostAsync();

	private async void OnConversationSelectionChanged(object? sender, SelectionChangedEventArgs e) {
		if (ConversationList.SelectedItem is not ConversationRow row) {
			return;
		}
		if (row.ConversationId == CurrentConversationId && ThreadMessages.Count > 0) {
			return;
		}
		CurrentConversationId = row.ConversationId;
		CurrentSearchQuery = null;
		SearchBox.Text = string.Empty;
		CurrentConversationTitle.Text = row.Title;
		ChatThreadControl.IsComposerVisible = row.CanSend;
		UpdateMioStateBadge(row.MioState, null);
		await LoadMessagesAsync(CurrentConversationId, reset: true);
	}

	private async void OnLoadOlderClicked(object? sender, RoutedEventArgs e) {
		if (!CurrentHasMore || string.IsNullOrWhiteSpace(CurrentNextCursor)) {
			return;
		}
		await LoadMessagesAsync(CurrentConversationId, reset: false, before: CurrentNextCursor);
	}

	private async void OnSearchBoxKeyDown(object? sender, KeyEventArgs e) {
		if (e.Key == Key.Enter) {
			CurrentSearchQuery = string.IsNullOrWhiteSpace(SearchBox.Text) ? null : SearchBox.Text.Trim();
			await LoadMessagesAsync(CurrentConversationId, reset: true);
		}
	}

	private async void OnSearchClicked(object? sender, RoutedEventArgs e) {
		CurrentSearchQuery = string.IsNullOrWhiteSpace(SearchBox.Text) ? null : SearchBox.Text.Trim();
		await LoadMessagesAsync(CurrentConversationId, reset: true);
	}

	private void OnOpenApprovalsDrawerClicked(object? sender, RoutedEventArgs e) => OpenDrawer("approvals");
	private void OnOpenStatusDrawerClicked(object? sender, RoutedEventArgs e) => OpenDrawer("status");
	private void OnOpenSettingsDrawerClicked(object? sender, RoutedEventArgs e) => OpenDrawer("settings");
	private void OnOpenLatestTraceClicked(object? sender, RoutedEventArgs e) => OpenDrawer("trace");
	private void OnCloseDrawerClicked(object? sender, RoutedEventArgs e) => RightDrawerBorder.IsVisible = false;
	private void OnDismissFooterStatusClicked(object? sender, RoutedEventArgs e) => FooterStatusBar.IsVisible = false;

	private void OnPinTopToggled(object? sender, RoutedEventArgs e) {
		bool pinned = PinTopButton.IsChecked == true;
		Topmost = pinned;
		Settings.AlwaysOnTop = pinned;
		Settings.Save();
	}

	private async void OnOpenWebUiClicked(object? sender, RoutedEventArgs e) => await Api.OpenWebUiAsync();

	private async void OnReconnectHostClicked(object? sender, RoutedEventArgs e) => await SyncAllFromHostAsync();

	private void OnStartIndependentHostClicked(object? sender, RoutedEventArgs e) {
		try {
			string? configDir = Path.GetDirectoryName(HostConfig.ConfigPath);
			if (string.IsNullOrWhiteSpace(configDir)) {
				ShowFooterNotice("找不到 mio.local.json 所在目录。");
				return;
			}
			var output = new DirectoryInfo(AppContext.BaseDirectory);
			string[] candidates = [
				output.FullName,
				configDir,
				Path.GetFullPath(Path.Combine(output.FullName, "..", "..", "..", "..", "Mio.Host", "bin", output.Parent?.Name ?? "Debug", "net10.0")),
				Path.GetFullPath(Path.Combine(configDir, "src", "Mio.Host", "bin", "Debug", "net10.0")),
				Path.GetFullPath(Path.Combine(configDir, "src", "Mio.Host", "bin", "Release", "net10.0"))
			];
			string? binary = candidates
				.SelectMany(loc => new[] { Path.Combine(loc, "Mio.Host.exe"), Path.Combine(loc, "Mio.Host.dll") })
				.FirstOrDefault(File.Exists);

			if (binary is null) {
				ShowFooterNotice("未找到已编译的 Mio.Host，请先独立启动 Mio.Host 服务端。");
				return;
			}

			bool isDll = binary.EndsWith(".dll", StringComparison.OrdinalIgnoreCase);
			var psi = new ProcessStartInfo(isDll ? "dotnet" : binary) {
				WorkingDirectory = configDir,
				UseShellExecute = false,
				CreateNoWindow = true
			};
			if (isDll) {
				psi.ArgumentList.Add(binary);
			}
			psi.ArgumentList.Add("run");
			psi.ArgumentList.Add("--config");
			psi.ArgumentList.Add(HostConfig.ConfigPath);
			Process.Start(psi)?.Dispose();
			ShowFooterNotice("已独立启动 Mio.Host 后台进程，正在等待自动连接…");
		}
		catch (Exception ex) {
			ShowFooterNotice($"启动本机宿主失败：{ex.Message}");
		}
	}

	private async void OnRefreshApprovalsClicked(object? sender, RoutedEventArgs e) => await RefreshApprovalsAsync();
	private async void OnRefreshStatusClicked(object? sender, RoutedEventArgs e) => await RefreshStatusPanelAsync();

	private async void OnEnableAutoWindow30Clicked(object? sender, RoutedEventArgs e) {
		await Api.CreateAutoWindowAsync(30, "桌面端快捷开启 30 分钟自动批准");
		await RefreshApprovalsAsync();
	}

	private async void OnEnableAutoWindow60Clicked(object? sender, RoutedEventArgs e) {
		await Api.CreateAutoWindowAsync(60, "桌面端快捷开启 60 分钟自动批准");
		await RefreshApprovalsAsync();
	}

	private async void OnRevokeAutoWindowClicked(object? sender, RoutedEventArgs e) {
		await Api.RevokeAutoWindowAsync();
		await RefreshApprovalsAsync();
	}

	private void OnOpenTerritoryClicked(object? sender, RoutedEventArgs e) {
		if (!string.IsNullOrWhiteSpace(HostConfig.TerritoryRoot)) {
			Directory.CreateDirectory(HostConfig.TerritoryRoot);
			MioApiClient.OpenExternal(HostConfig.TerritoryRoot);
		}
	}

	private void OnOpenLogsClicked(object? sender, RoutedEventArgs e) {
		string logsDir = Path.Combine(HostConfig.StateDirectory, "logs");
		Directory.CreateDirectory(logsDir);
		MioApiClient.OpenExternal(logsDir);
	}

	private async void OnRestartKernelClicked(object? sender, RoutedEventArgs e) {
		bool ok = await Api.RestartKernelAsync();
		ShowFooterNotice(ok ? "已请求重建模型内核。" : "重建内核失败（可能正在生成回复）。");
	}

	private async void OnRestartHostClicked(object? sender, RoutedEventArgs e) {
		bool ok = await Api.RestartHostAsync();
		ShowFooterNotice(ok ? "已向宿主发送优雅重启指令。" : "发送重启指令失败。");
	}

	private void OnAutoStartRadioChanged(object? sender, RoutedEventArgs e) {
		if (InitializingSettingsUi || (sender is RadioButton rb && rb.IsChecked != true)) {
			return;
		}
		AutoStartMode mode = AutoStartMode.Off;
		if (AutoStartSilentRadio.IsChecked == true) {
			mode = AutoStartMode.Silent;
		}
		else if (AutoStartShowRadio.IsChecked == true) {
			mode = AutoStartMode.ShowWindow;
		}

		try {
			AutoStartManager.ApplyMode(mode, HostConfig.ConfigPath);
			Settings.AutoStart = mode;
			Settings.Save();
			AutoStartHintText.Text = GetAutoStartDescription(mode);
		}
		catch (Exception ex) {
			AutoStartHintText.Text = $"写入开机自启失败：{ex.Message}";
		}
	}

	private static string GetAutoStartDescription(AutoStartMode mode) => mode switch {
		AutoStartMode.Off => "当前状态：已关闭开机自启。",
		AutoStartMode.Silent => "当前状态：开机时将静默启动到系统托盘，不打扰桌面。",
		AutoStartMode.ShowWindow => "当前状态：开机时将自动启动并弹出原生对话窗口。",
		_ => string.Empty
	};

	private void OnNotificationSettingChanged(object? sender, RoutedEventArgs e) {
		if (InitializingSettingsUi) {
			return;
		}
		Settings.NotificationsEnabled = NotificationsEnabledCheck.IsChecked == true;
		Settings.NotificationSoundEnabled = NotificationSoundCheck.IsChecked == true;
		Settings.Save();
	}

	private void OnTestNotificationClicked(object? sender, RoutedEventArgs e) {
		Notifications.Show(
			"御坂澪（测试通知）",
			"喂，我刚刚有件事想找你聊聊，点这里就能直接回到对话窗口哦！",
			"点击打开对话窗口",
			() => BringToFront(),
			force: true);
	}

	private void OnThemeComboChanged(object? sender, SelectionChangedEventArgs e) {
		if (InitializingSettingsUi) {
			return;
		}
		string appearanceStr = (AppearanceCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "System";
		string accentStr = (AccentCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "Blue";
		Settings.Appearance = appearanceStr;
		Settings.Accent = accentStr;
		Settings.Save();
		App.ApplyArcTheme(Settings);
	}

	private sealed record PendingSendRecord(string Text, List<string> FilePaths);

	private sealed class ConversationRow {
		public required string ConversationId { get; init; }
		public required string Title { get; init; }
		public required string ChannelLabel { get; init; }
		public required bool CanSend { get; init; }
		public string MioState { get; set; } = "idle";
		public string Preview { get; set; } = string.Empty;
		public string TimeLabel { get; set; } = string.Empty;

		public static ConversationRow From(ConversationItem item) {
			string ch = item.ChannelType.ToLowerInvariant() switch {
				"unified" => "主线",
				"qq" => "QQ",
				"telegram" => "TG",
				"web" => "Web",
				_ => item.ChannelType
			};
			return new ConversationRow {
				ConversationId = item.ConversationId,
				Title = string.IsNullOrWhiteSpace(item.Title) ? item.ConversationId : item.Title,
				ChannelLabel = ch,
				CanSend = item.CanSend,
				MioState = item.MioState,
				Preview = string.IsNullOrWhiteSpace(item.LastMessagePreview) ? "暂无消息" : item.LastMessagePreview,
				TimeLabel = item.LastMessageAt.HasValue ? item.LastMessageAt.Value.ToLocalTime().ToString("HH:mm") : string.Empty
			};
		}

		public void UpdatePreview(string preview, DateTimeOffset at) {
			Preview = preview;
			TimeLabel = at.ToLocalTime().ToString("HH:mm");
		}
	}
}
