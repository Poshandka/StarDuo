using CoreGraphics;
using StarDuo.ModLibrary;
using System.Runtime.InteropServices;
using UIKit;
using Foundation;
using Library = StarDuo.ModLibrary.ModLibrary;

namespace StarDuo.ModManagement;

internal sealed class ModDetailsRow : UITableViewCell
{
    internal const string Reuse = "StarDuoModDetailsRow";
    private readonly UILabel description = Label(UIFont.PreferredBody);
    private readonly UILabel caption = Label(UIFont.PreferredFootnote, UIColor.SecondaryLabel);
    private readonly UIButton files = UIButton.FromType(UIButtonType.System);
    private readonly UILabel status = Label(UIFont.PreferredFootnote, UIColor.SecondaryLabel);
    private readonly UILabel error = Label(UIFont.PreferredFootnote, UIColor.SystemRed);
    private readonly UISwitch perspective = new()
    {
        AccessibilityLabel = "三维透视", AccessibilityIdentifier = "StarDuoShaderPerspective"
    };
    private readonly UIStackView perspectiveLine;
    private readonly UILabel perspectiveHint = Label(UIFont.PreferredFootnote, UIColor.SecondaryLabel);
    private ModCatalogEntry? currentEntry;
    private readonly UIImageView preview = new()
    {
        ContentMode = UIViewContentMode.ScaleAspectFit,
        IsAccessibilityElement = true,
        AccessibilityIdentifier = "StarDuoModPreview"
    };

    [DllImport("__Internal", EntryPoint = "starduo_create_mod_preview")]
    private static extern IntPtr CreatePreview(string path, int crop);

    public ModDetailsRow(Action<ModPackage,bool> setPerspective) : base(UITableViewCellStyle.Default, Reuse)
    {
        SelectionStyle = UITableViewCellSelectionStyle.None;
        AccessibilityIdentifier = Reuse;
        description.AccessibilityIdentifier = "StarDuoModDescription";
        var height = preview.HeightAnchor.ConstraintEqualTo(204);
        height.Priority = 750;
        height.Active = true;
        var title = Label(UIFont.PreferredBody);
        title.Text = "三维透视";
        perspectiveLine = new UIStackView([title, perspective]) { Alignment = UIStackViewAlignment.Center, Spacing = 10 };
        perspective.SetContentHuggingPriority(1000, UILayoutConstraintAxis.Horizontal);
        void CommitPerspective()
        {
            if (currentEntry is { State.Perspective.Enabled: not null } entry) setPerspective(entry.Package, perspective.On);
        }
        title.UserInteractionEnabled = true;
        title.AddGestureRecognizer(new UITapGestureRecognizer(() =>
        {
            if (!perspective.Enabled) return;
            perspective.SetState(!perspective.On, true);
            CommitPerspective();
        }));
        perspective.ValueChanged += (_, _) => CommitPerspective();
        files.AccessibilityIdentifier = "StarDuoModNexusFiles";
        files.TitleLabel!.AdjustsFontSizeToFitWidth = true;
        files.TitleLabel.MinimumScaleFactor = 0.76f;
        files.TouchUpInside += (_, _) =>
        {
            // Derive the destination from a numeric Nexus ID, never a manifest URL.
            if (currentEntry?.Package.NexusFilesUrl is { } url && NSUrl.FromString(url) is { } target)
                UIApplication.SharedApplication.OpenUrl(target, new UIApplicationOpenUrlOptions(), null);
        };
        var stack = new UIStackView([description, files, perspectiveLine, perspectiveHint, preview, caption, status, error])
        {
            Axis = UILayoutConstraintAxis.Vertical,
            Spacing = 8,
            TranslatesAutoresizingMaskIntoConstraints = false
        };
        ContentView.AddSubview(stack);
        var margins = ContentView.LayoutMarginsGuide;
        NSLayoutConstraint.ActivateConstraints([
            stack.TopAnchor.ConstraintEqualTo(ContentView.TopAnchor, 8),
            stack.BottomAnchor.ConstraintEqualTo(ContentView.BottomAnchor, -12),
            stack.LeadingAnchor.ConstraintEqualTo(margins.LeadingAnchor),
            stack.TrailingAnchor.ConstraintEqualTo(margins.TrailingAnchor)
        ]);
    }

    public void SetEntry(ModCatalogEntry entry, ModPresentation? presentation, UIImage? thumbnail,
        bool readFailed, bool currentLaunch, bool canEdit)
    {
        currentEntry = entry;
        files.Hidden = entry.Package.NexusFilesUrl is null;
        files.SetTitle(files.Hidden ? null : $"打开 N 网下载页 · #{entry.Package.NexusId} ↗", UIControlState.Normal);
        files.AccessibilityHint = "在浏览器中查看作者发布的版本和文件";
        var setting = entry.State.Perspective;
        perspectiveLine.Hidden = perspectiveHint.Hidden = setting is null;
        perspectiveHint.Text = setting?.Error ?? ShaderPerspective.Hint;
        perspective.On = setting?.Enabled == true;
        UpdateEditability(canEdit);
        description.Text = readFailed ? "暂时无法读取模组简介"
            : presentation is null ? "正在读取简介…"
            : presentation.Description.Length == 0 ? "作者未提供功能简介" : presentation.Description;
        preview.Image = thumbnail;
        preview.Hidden = thumbnail is null;
        preview.AccessibilityLabel = presentation?.Preview?.Caption;
        caption.Text = presentation?.Preview?.Caption;
        caption.Hidden = preview.Hidden;
        var lines = new List<string> { entry.Package.UniqueID };
        if (string.Equals(entry.Package.UniqueID, Library.RadianceId, StringComparison.OrdinalIgnoreCase))
            lines.Add("进入农场后，点顶部「按键设置」中的「SDV 调色盘」，可直接触控调整颜色和预设。");
        if (entry.Runtime.Code != "not-started")
            lines.Add((currentLaunch ? "本次启动 · " : "上次启动 · ") + entry.Runtime.Label);
        if (entry.DependencyReport.Length > 0) lines.Add(entry.DependencyReport);
        status.Text = string.Join("\n", lines);
        string firstLine = entry.Runtime.Details.Split(['\n', '\r'], 2)[0];
        error.Hidden = !entry.Runtime.IsError;
        error.Text = firstLine.Length == 0 ? entry.Runtime.Reason
            : entry.Runtime.Reason + "\n" + (firstLine.Length > 200 ? firstLine[..200] + "…" : firstLine);
    }

    public void UpdateEditability(bool canEdit)
    {
        files.Enabled = canEdit;
        perspective.Enabled = canEdit && currentEntry?.State.Perspective?.Enabled is not null;
    }

    internal static (ModPresentation Presentation, CGImage? Bitmap) Read(Library library, ModPackage package)
    {
        var presentation = library.GetPresentation(package);
        var handle = presentation.Preview is { } art ? CreatePreview(art.File, art.Crop) : IntPtr.Zero;
        return (presentation, handle == IntPtr.Zero ? null : ObjCRuntime.Runtime.GetINativeObject<CGImage>(handle, true));
    }

    private static UILabel Label(UIFont font, UIColor? color = null) => new()
    {
        Font = font,
        TextColor = color ?? UIColor.Label,
        Lines = 0,
        AdjustsFontForContentSizeCategory = true
    };
}
