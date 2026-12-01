using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;

namespace Mio.Desktop.Views;

public sealed partial class NotificationToastWindow : Window {
	private readonly Action? OnClickAction;
	private readonly DispatcherTimer DismissTimer;

	public NotificationToastWindow() {
		InitializeComponent();
		DismissTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(8) };
		DismissTimer.Tick += (_, _) => Close();
	}

	public NotificationToastWindow(string title, string body, string hint, Action? onClick) : this() {
		TitleText.Text = title;
		BodyText.Text = body;
		HintText.Text = hint;
		TimeText.Text = DateTime.Now.ToString("HH:mm");
		OnClickAction = onClick;
		Opened += OnWindowOpened;
	}

	private void OnWindowOpened(object? sender, EventArgs e) {
		PositionBottomRight();
		DismissTimer.Start();
	}

	public void PositionBottomRight(int stackIndex = 0) {
		var screen = Screens.Primary;
		if (screen is null) {
			return;
		}
		var area = screen.WorkingArea;
		double scale = screen.Scaling;
		int w = (int)(Width * scale);
		int h = (int)(Math.Max(Bounds.Height, 108) * scale);
		int margin = (int)(16 * scale);
		int gap = (int)(12 * scale);
		int x = area.Right - w - margin;
		int y = area.Bottom - h - margin - (stackIndex * (h + gap));
		Position = new PixelPoint(x, Math.Max(area.Y + margin, y));
	}

	private void OnCardPressed(object? sender, PointerPressedEventArgs e) {
		DismissTimer.Stop();
		Close();
		OnClickAction?.Invoke();
	}

	private void OnCloseClicked(object? sender, RoutedEventArgs e) {
		e.Handled = true;
		DismissTimer.Stop();
		Close();
	}

	private void OnCardPointerEntered(object? sender, PointerEventArgs e) => DismissTimer.Stop();

	private void OnCardPointerExited(object? sender, PointerEventArgs e) => DismissTimer.Start();

	protected override void OnClosed(EventArgs e) {
		DismissTimer.Stop();
		base.OnClosed(e);
	}
}
