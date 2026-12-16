using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.Styling;

namespace Iseberg;

public static class DesktopTheme
{
    private static readonly Dictionary<string, object> resources = [];
    private static WeakReference<Application>? subscribedApp;
    public static bool IsDark { get; private set; }
    public static bool HighContrast { get; private set; }
    public static double TextScale { get; private set; } = 1;
    public static event Action? Changed;

    public static void Refresh(bool? highContrast = null)
    {
        var contrast = new HighContrastInfo { Size = (uint)Marshal.SizeOf<HighContrastInfo>() };
        HighContrast = highContrast ?? (OperatingSystem.IsWindows() &&
            SystemParametersInfo(0x0042, contrast.Size, ref contrast, 0) && (contrast.Flags & 1) != 0);
        var metrics = new NonClientMetrics { Size = (uint)Marshal.SizeOf<NonClientMetrics>() };
        var hasMetrics = OperatingSystem.IsWindows() && SystemParametersInfo(0x0029, metrics.Size, ref metrics, 0);
        var dpi = OperatingSystem.IsWindowsVersionAtLeast(10) ? GetDpiForSystem() : 96;
        var fontSize = hasMetrics ? Math.Max(12, Math.Abs(metrics.MessageFont.Height) * 96.0 / dpi) : 12;
        TextScale = fontSize / 12;
        resources["DesktopFontFamily"] = new FontFamily(hasMetrics && !string.IsNullOrWhiteSpace(metrics.MessageFont.FaceName)
            ? metrics.MessageFont.FaceName : "Segoe UI, Noto Sans, DejaVu Sans");
        resources["DesktopFontSize"] = fontSize;
        IsDark = !HighContrast && Application.Current?.ActualThemeVariant == ThemeVariant.Dark;
        void SetBrush(string name, int index, string light, string dark)
        {
            if (HighContrast && OperatingSystem.IsWindows())
            {
                var rgb = GetSysColor(index);
                resources[name] = new SolidColorBrush(Color.FromRgb((byte)rgb, (byte)(rgb >> 8), (byte)(rgb >> 16)));
            }
            else resources[name] = new SolidColorBrush(Color.Parse(IsDark ? dark : light));
        }
        SetBrush("WindowBrush", 5, "#FFFFFF", "#181E28");
        SetBrush("WindowTextBrush", 8, "#182233", "#EDF1F7");
        SetBrush("ControlBrush", 15, "#F3F5F8", "#222A36");
        SetBrush("ControlTextBrush", 18, "#24334A", "#E1E8F2");
        SetBrush("BorderBrush", 16, "#CCD4DE", "#435063");
        SetBrush("DisabledTextBrush", 17, "#637186", "#A3B0C3");
        SetBrush("SelectionBrush", 13, "#175FBF", "#2867BF");
        SetBrush("SelectionTextBrush", 14, "#FFFFFF", "#FFFFFF");
        SetBrush("HoverBrush", 13, "#E1EBF8", "#354359");
        SetBrush("ActiveToolBrush", 13, "#DCEAFF", "#304E73");
        SetBrush("AccentInkBrush", 18, "#155DB4", "#91C7FF");
        SetBrush("RunInkBrush", 18, "#087346", "#6AE1B0");
        SetBrush("ErrorInkBrush", 18, "#BD2F3E", "#FF929B");
        SetBrush("InputBrush", 5, "#FFFFFF", "#181E28");
        SetBrush("OptionsButtonBrush", 15, "#EDF1F6", "#303B4B");
        resources["DialogBrush"] = resources["WindowBrush"];
        foreach (var key in new[] { "OptionsFrameBrush", "OptionsTreeBrush", "OptionsGroupBrush",
            "OptionsInputBorderBrush", "OptionsButtonBorderBrush", "OptionsDisabledBorderBrush" })
            resources[key] = resources["BorderBrush"];
        SetBrush("RedChannelBrush", 5, "#F08080", "#984251");
        SetBrush("GreenChannelBrush", 5, "#80B080", "#366945");
        SetBrush("BlueChannelBrush", 5, "#8080F0", "#414E9A");
        foreach (var key in new[] { "ThemeBackgroundBrush", "ThemeControlLowBrush", "ThemeControlMidBrush", "ThemeControlHighBrush", "ThemeControlVeryHighBrush" })
            resources[key] = resources["ControlBrush"]!;
        resources["ThemeForegroundBrush"] = resources["ControlTextBrush"]!;
        foreach (var key in new[] { "ThemeBorderLowBrush", "ThemeBorderMidBrush", "ThemeBorderHighBrush" })
            resources[key] = resources["BorderBrush"]!;
        resources["ThemeAccentBrush"] = resources["SelectionBrush"]!;
        resources["ThemeAccentForegroundBrush"] = resources["SelectionTextBrush"]!;
        Changed?.Invoke();
    }

    public static IBrush Brush(string name) => (IBrush)resources[name];

    internal static void ApplyResources(Control control)
    {
        foreach (var (key, value) in resources) control.Resources[key] = value;
    }

    internal static void ApplyWindow(Window window)
    {
        Start();
        if (window.Classes.Contains("iseberg")) return;
        window.Classes.Add("iseberg");
        window.Styles.Add(new WorkbenchStyles());
        ApplyResources(window);
        void RefreshResources() => ApplyResources(window);
        Changed += RefreshResources;
        window.Closed += (_, _) => Changed -= RefreshResources;
    }

    public static void Start()
    {
        var app = Application.Current;
        if (subscribedApp is not null && subscribedApp.TryGetTarget(out var subscribed))
        {
            if (subscribed == app) return;
            subscribed.ActualThemeVariantChanged -= ThemeChanged;
            if (subscribed.PlatformSettings is { } previous) previous.ColorValuesChanged -= SystemColorsChanged;
        }
        Refresh();
        if (app is null) return;
        subscribedApp = new(app);
        app.ActualThemeVariantChanged += ThemeChanged;
        if (app.PlatformSettings is { } platform) platform.ColorValuesChanged += SystemColorsChanged;
    }

    private static void ThemeChanged(object? sender, EventArgs args) => Refresh();

    private static void SystemColorsChanged(object? sender, Avalonia.Platform.PlatformColorValues args) =>
        Dispatcher.UIThread.Post(() => Refresh());

    [StructLayout(LayoutKind.Sequential)]
    private struct HighContrastInfo { public uint Size; public uint Flags; public IntPtr Scheme; }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct LogFont
    {
        public int Height, Width, Escapement, Orientation, Weight;
        public byte Italic, Underline, StrikeOut, CharacterSet, OutPrecision, ClipPrecision, Quality, PitchAndFamily;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string? FaceName;
    }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NonClientMetrics
    {
        public uint Size;
        public int BorderWidth, ScrollWidth, ScrollHeight, CaptionWidth, CaptionHeight;
        public LogFont CaptionFont;
        public int SmallCaptionWidth, SmallCaptionHeight;
        public LogFont SmallCaptionFont;
        public int MenuWidth, MenuHeight;
        public LogFont MenuFont, StatusFont, MessageFont;
        public int PaddedBorderWidth;
    }
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SystemParametersInfo(uint action, uint parameter, ref HighContrastInfo info, uint flags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SystemParametersInfo(uint action, uint parameter, ref NonClientMetrics info, uint flags);
    [DllImport("user32.dll")]
    private static extern uint GetSysColor(int index);
    [DllImport("user32.dll")]
    private static extern uint GetDpiForSystem();
}
