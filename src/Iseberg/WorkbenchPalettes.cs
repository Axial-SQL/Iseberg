using Iseberg.Core;

namespace Iseberg;

internal static class WorkbenchPalettes
{
    // Preserve saved color dictionaries, including preferences written by older versions.
    public static EditorTheme Resolve(EditorTheme saved)
    {
        if (saved.Name != EditorTheme.SystemName || EditorTheme.DefaultColors().Any(p => saved.Colors.GetValueOrDefault(p.Key) != p.Value))
            return saved;
        return Create(saved.Name, DesktopTheme.IsDark, darkConsole: true);
    }

    public static EditorTheme Create(string name, bool dark, bool darkConsole)
    {
        var theme = new EditorTheme { Name = name };
        var colors = theme.Colors;
        void Pane(string prefix, bool dim)
        {
            foreach (var (kind, light, night) in Tokens) colors[prefix + "." + kind] = dim ? night : light;
        }
        Pane("Script", dark);
        Pane("Console", darkConsole);
        colors["Console.TextBackground"] = colors["Console.Background"];
        colors["Xml.Comment"] = colors["Script.Comment"];
        colors["Xml.Tag"] = colors["Script.Keyword"];
        colors["Xml.Attribute"] = colors["Script.Variable"];
        colors["Xml.Value"] = colors["Script.String"];
        colors["Stream.Warning"] = darkConsole ? "#F6CC70" : "#805A04";
        colors["Stream.Verbose"] = darkConsole ? "#91C7FF" : "#175BA5";
        colors["Stream.Debug"] = darkConsole ? "#D6B0FF" : "#7133A1";
        colors["Stream.Error"] = darkConsole ? "#FF929B" : "#B62036";
        return theme;
    }

    private static readonly (string Token, string Light, string Dark)[] Tokens =
    [
        ("Background", "#FFFFFF", "#151C28"), ("Foreground", "#000000", "#E5ECF6"),
        ("Comment", "#466753", "#93BBA3"), ("Keyword", "#7640AC", "#D5B4FF"),
        ("String", "#984524", "#FFB68B"), ("Variable", "#92365C", "#FF99C1"),
        ("Number", "#6745A9", "#C5ABFF"), ("Command", "#145DB3", "#83C4FF"),
        ("Function", "#145DB3", "#83C4FF"), ("Attribute", "#166861", "#78D7CD"),
        ("CommandArgument", "#3C5171", "#CCD9EE"), ("Label", "#7640AC", "#D5B4FF"),
        ("Parameter", "#17685C", "#78D7CD"), ("Type", "#17685C", "#78D7CD"),
        ("Operator", "#34465D", "#DDE5F5"), ("Member", "#34465D", "#DDE5F5")
    ];
}
