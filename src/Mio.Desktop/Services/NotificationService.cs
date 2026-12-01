using System.Runtime.InteropServices;
using Avalonia.Threading;
using Mio.Desktop.Views;

namespace Mio.Desktop.Services;

/// <summary>桌面右下角消息通知服务：支持澪主动消息与权限审批提醒、点击直达窗口及系统提示音。</summary>
public sealed class NotificationService {
	[DllImport("user32.dll")]
	private static extern bool MessageBeep(uint uType);

	private const uint MbIconAsterisk = 0x00000040;
	private readonly List<NotificationToastWindow> ActiveToasts = [];
	private readonly DesktopSettings Settings;

	public NotificationService(DesktopSettings settings) {
		Settings = settings;
	}

	public void Show(string title, string body, string hint, Action? onClick, bool force = false) {
		if (!force && !Settings.NotificationsEnabled) {
			return;
		}

		Dispatcher.UIThread.Post(() => {
			if (Settings.NotificationSoundEnabled) {
				try {
					MessageBeep(MbIconAsterisk);
				}
				catch {
					// Ignore sound playback failure.
				}
			}

			// Cap visible toasts to 3 to keep screen tidy.
			while (ActiveToasts.Count >= 3) {
				NotificationToastWindow oldest = ActiveToasts[0];
				ActiveToasts.RemoveAt(0);
				oldest.Close();
			}

			var toast = new NotificationToastWindow(title, body, hint, onClick);
			ActiveToasts.Add(toast);
			toast.Closed += (_, _) => {
				ActiveToasts.Remove(toast);
				RepositionAll();
			};
			toast.Show();
			RepositionAll();
		});
	}

	private void RepositionAll() {
		for (int i = 0; i < ActiveToasts.Count; i++) {
			ActiveToasts[i].PositionBottomRight(i);
		}
	}
}
