using System.Drawing.Drawing2D;
using System.Reflection;

namespace Mio.Tray;

/// <summary>Windows 托盘程序配色、资源加载（图标/头像）与圆角/圆形绘图辅助。</summary>
internal static class MioTheme {
	internal static readonly Color SailorBlue = Color.FromArgb(59, 91, 219);
	internal static readonly Color OceanDeep = Color.FromArgb(40, 66, 178);
	internal static readonly Color SkySoft = Color.FromArgb(235, 241, 255);
	internal static readonly Color Surface = Color.FromArgb(248, 250, 255);
	internal static readonly Color Card = Color.White;
	internal static readonly Color Ink = Color.FromArgb(24, 32, 66);
	internal static readonly Color InkMuted = Color.FromArgb(92, 107, 148);
	internal static readonly Color Line = Color.FromArgb(220, 229, 250);
	internal static readonly Color Ok = Color.FromArgb(25, 148, 115);
	internal static readonly Color Warn = Color.FromArgb(217, 119, 6);
	internal static readonly Color Danger = Color.FromArgb(217, 56, 90);
	internal static readonly Color Mute = Color.FromArgb(148, 163, 184);

	internal static Icon LoadAppIcon() {
		using Stream? stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("Mio.Tray.Assets.mio.ico");
		return stream is not null ? new Icon(stream) : (Icon)SystemIcons.Application.Clone();
	}

	internal static Image? LoadAvatar() {
		using Stream? stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("Mio.Tray.Assets.mio-avatar.jpg");
		if (stream is null) {
			return null;
		}
		using var raw = Image.FromStream(stream);
		return new Bitmap(raw);
	}

	internal static GraphicsPath RoundedRect(Rectangle rect, int radius) {
		int d = Math.Max(2, radius * 2);
		var path = new GraphicsPath();
		path.AddArc(rect.X, rect.Y, d, d, 180, 90);
		path.AddArc(rect.Right - d, rect.Y, d, d, 270, 90);
		path.AddArc(rect.Right - d, rect.Bottom - d, d, d, 0, 90);
		path.AddArc(rect.X, rect.Bottom - d, d, d, 90, 90);
		path.CloseFigure();
		return path;
	}

	internal static void DrawCircularImage(Graphics g, Image image, Rectangle bounds, Color ring_color, float ring_width) {
		g.SmoothingMode = SmoothingMode.AntiAlias;
		g.InterpolationMode = InterpolationMode.HighQualityBicubic;
		using var clip = new GraphicsPath();
		clip.AddEllipse(bounds);
		using Region previous = g.Clip;
		g.SetClip(clip, CombineMode.Intersect);
		int min = Math.Min(image.Width, image.Height);
		var src = new Rectangle((image.Width - min) / 2, (image.Height - min) / 2, min, min);
		g.DrawImage(image, bounds, src, GraphicsUnit.Pixel);
		g.Clip = previous;
		if (ring_width > 0) {
			using var pen = new Pen(ring_color, ring_width);
			g.DrawEllipse(pen, bounds);
		}
	}
}

/// <summary>托盘右键菜单的自定义浅色主题渲染器。</summary>
internal sealed class MioMenuRenderer : ToolStripProfessionalRenderer {
	internal MioMenuRenderer() : base(new Palette()) {
		RoundedEdges = false;
	}

	protected override void OnRenderToolStripBackground(ToolStripRenderEventArgs e) {
		using var brush = new SolidBrush(MioTheme.Card);
		e.Graphics.FillRectangle(brush, e.AffectedBounds);
	}

	protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e) {
		using var pen = new Pen(MioTheme.Line);
		Rectangle r = e.AffectedBounds;
		e.Graphics.DrawRectangle(pen, r.X, r.Y, r.Width - 1, r.Height - 1);
	}

	protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e) {
		if (!e.Item.Enabled) {
			return;
		}
		if (e.Item.Selected) {
			e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
			var rect = new Rectangle(6, 2, e.Item.Width - 12, e.Item.Height - 4);
			using GraphicsPath path = MioTheme.RoundedRect(rect, 7);
			using var brush = new SolidBrush(MioTheme.SkySoft);
			e.Graphics.FillPath(brush, path);
		}
	}

	protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e) {
		e.TextColor = !e.Item.Enabled ? MioTheme.InkMuted : ((e.Item.Tag as string) == "danger" ? MioTheme.Danger : e.Item.Selected ? MioTheme.SailorBlue : MioTheme.Ink);
		base.OnRenderItemText(e);
	}

	protected override void OnRenderSeparator(ToolStripSeparatorRenderEventArgs e) {
		int y = e.Item.Height / 2;
		using var pen = new Pen(MioTheme.Line);
		e.Graphics.DrawLine(pen, 14, y, e.Item.Width - 14, y);
	}

	/// <summary>托盘菜单颜色表，统一覆盖 WinForms 默认的蓝灰色配色。</summary>
	private sealed class Palette : ProfessionalColorTable {
		public override Color MenuBorder => MioTheme.Line;
		public override Color MenuItemBorder => Color.Transparent;
		public override Color MenuItemSelected => MioTheme.SkySoft;
		public override Color ToolStripDropDownBackground => MioTheme.Card;
		public override Color ImageMarginGradientBegin => MioTheme.Card;
		public override Color ImageMarginGradientMiddle => MioTheme.Card;
		public override Color ImageMarginGradientEnd => MioTheme.Card;
	}
}
