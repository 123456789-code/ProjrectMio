using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Mio.Desktop.Services;

namespace Mio.Desktop.Views;

public sealed partial class ImageLightboxWindow : Window {
	private readonly string LocalFilePath;

	public ImageLightboxWindow() {
		InitializeComponent();
		LocalFilePath = string.Empty;
	}

	public ImageLightboxWindow(string displayName, string localFilePath) : this() {
		LocalFilePath = localFilePath;
		Title = $"图片预览 · {displayName}";
		FileNameText.Text = displayName;
		if (File.Exists(localFilePath)) {
			PreviewImage.Source = new Bitmap(localFilePath);
		}
	}

	private void OnOpenExternalClicked(object? sender, RoutedEventArgs e) {
		if (File.Exists(LocalFilePath)) {
			MioApiClient.OpenExternal(LocalFilePath);
		}
	}

	private void OnOpenFolderClicked(object? sender, RoutedEventArgs e) {
		string? dir = Path.GetDirectoryName(LocalFilePath);
		if (!string.IsNullOrWhiteSpace(dir) && Directory.Exists(dir)) {
			MioApiClient.OpenExternal(dir);
		}
	}
}
