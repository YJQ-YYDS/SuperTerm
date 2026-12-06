using System.Xml.Linq;

namespace SuperTerm;

internal static class MacLoginItem
{
    private const string Label = "app.superterm.desktop.login";
    private static string LaunchAgent => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        "Library", "LaunchAgents", Label + ".plist");

    public static bool IsEnabled => OperatingSystem.IsMacOS() && File.Exists(LaunchAgent);

    public static void SetEnabled(bool enabled)
    {
        if (!OperatingSystem.IsMacOS()) return;
        string path = LaunchAgent;
        if (!enabled)
        {
            File.Delete(path);
            return;
        }

        var app = Directory.GetParent(AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar))?.Parent;
        if (app == null || !app.Name.EndsWith(".app", StringComparison.OrdinalIgnoreCase) ||
            !File.Exists(Path.Combine(app.FullName, "Contents", "Info.plist")))
            throw new IOException("请先将 SuperTerm.app 解压到本机目录，再启用登录时打开。");
        var plist = new XDocument(
            new XDocumentType("plist", "-//Apple//DTD PLIST 1.0//EN", "https://www.apple.com/DTDs/PropertyList-1.0.dtd", null),
            new XElement("plist", new XAttribute("version", "1.0"),
                new XElement("dict", new XElement("key", "Label"), new XElement("string", Label),
                    new XElement("key", "ProgramArguments"),
                    new XElement("array", new XElement("string", "/usr/bin/open"),
                        new XElement("string", "-a"), new XElement("string", app.FullName)),
                    new XElement("key", "RunAtLoad"), new XElement("true"),
                    new XElement("key", "LimitLoadToSessionType"), new XElement("string", "Aqua"))));
        ProfileStore.WriteAtomically(path, stream => plist.Save(stream));
    }
}
