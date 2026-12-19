using System.ComponentModel;
using System.Diagnostics;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using Microsoft.Win32;

namespace Desk.Bridge;

public sealed record ApplicationView(string Id, string Name, bool Available, string Detail);

// Explicit requests supply only a fixed app ID, never a path, arguments or URL.
public sealed class WindowsApplications
{
    public const string ChatGptWebUrl = "https://chatgpt.com/";
    private static readonly string[] Ids = ["wechat", "netease", "edge", "chatgpt"];
    private sealed record Target(string FileName, string? AppId = null);

    public static bool IsAllowed(string? appId) => appId is "wechat" or "netease" or "edge" or "chatgpt";
    public static string Name(string appId) => appId switch {
        "wechat" => "微信", "netease" => "网易云音乐", "edge" => "Edge 浏览器", "chatgpt" => "ChatGPT",
        _ => throw new InvalidDataException("仅支持打开微信、网易云音乐、Edge 和 ChatGPT。")
    };

    public IReadOnlyList<ApplicationView> List() => Ids.Select(id => {
        var target = Resolve(id);
        var detail = target is null ? "未找到本机安装，请先安装此应用。" :
            id == "chatgpt" ? target.AppId is null ? "ChatGPT 网页版（未检测到官方桌面版）" : "ChatGPT 官方桌面版" : "已检测到本机安装";
        return new ApplicationView(id, Name(id), target is not null, detail);
    }).ToArray();

    public string Open(string appId, CancellationToken ct)
    {
        var name = Name(appId); // Reject before discovery or starting any process.
        ct.ThrowIfCancellationRequested();
        var target = Resolve(appId);
        if (target is null) return $"没有找到{name}的本机安装，请先安装后再试。";
        var start = new ProcessStartInfo(target.FileName) { UseShellExecute = true };
        if (target.AppId is not null) start.ArgumentList.Add("shell:AppsFolder\\" + target.AppId);
        else if (appId != "chatgpt") start.WorkingDirectory = Path.GetDirectoryName(target.FileName)!;
        ct.ThrowIfCancellationRequested();
        try
        {
            using var process = Process.Start(start);
            return appId == "chatgpt" && target.AppId is null ? "已发送打开 ChatGPT 网页版的请求。" : $"已发送打开{name}的请求。";
        }
        catch (Win32Exception) { return $"无法打开{name}，请检查应用安装和 Windows 默认浏览器设置。"; }
        catch (InvalidOperationException) { return $"无法打开{name}，请检查应用安装后再试。"; }
    }

    public static string SearchUrl(string query)
    {
        if (string.IsNullOrWhiteSpace(query) || query.Any(char.IsControl))
            throw new InvalidDataException("请输入 1 到 200 个字符的搜索关键词，不可包含控制字符。");
        query = query.Trim();
        if (query.Length > 200)
            throw new InvalidDataException("搜索关键词最多为 200 个字符。");
        return "https://www.bing.com/search?q=" + Uri.EscapeDataString(query);
    }

    public string Search(string query, CancellationToken ct)
    {
        var url = SearchUrl(query); // Query text can only become one encoded search parameter.
        ct.ThrowIfCancellationRequested();
        var target = Resolve("edge");
        if (target is null) return "没有找到 Edge 浏览器的本机安装，请先安装后再试。";
        var start = new ProcessStartInfo(target.FileName) {
            UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(target.FileName)!
        };
        start.ArgumentList.Add(url);
        ct.ThrowIfCancellationRequested();
        try
        {
            using var process = Process.Start(start);
            return "已发送在 Edge 浏览器搜索的请求。";
        }
        catch (Win32Exception) { return "无法打开 Edge 搜索，请检查浏览器安装后再试。"; }
        catch (InvalidOperationException) { return "无法打开 Edge 搜索，请检查浏览器安装后再试。"; }
    }

    // App Paths values must be one local executable with the expected file name.
    public static bool IsExecutablePath(string appId, string? candidate)
    {
        if (!IsAllowed(appId) || string.IsNullOrWhiteSpace(candidate) || candidate.StartsWith(@"\\", StringComparison.Ordinal) ||
            !Path.IsPathFullyQualified(candidate) || candidate.IndexOfAny(['"', '\r', '\n', '\0']) >= 0) return false;
        var file = Path.GetFileName(candidate);
        return appId switch {
            "wechat" => file.Equals("Weixin.exe", StringComparison.OrdinalIgnoreCase) || file.Equals("WeChat.exe", StringComparison.OrdinalIgnoreCase),
            "netease" => file.Equals("cloudmusic.exe", StringComparison.OrdinalIgnoreCase),
            "edge" => file.Equals("msedge.exe", StringComparison.OrdinalIgnoreCase),
            _ => false
        };
    }

    // A Start menu display name can say ChatGPT while the actual package is Codex.
    // Trust only the ChatGPT package identity and the official publisher family.
    public static string? ChatGptAppId(string packageFullName, string manifestXml)
    {
        var match = Regex.Match(packageFullName,
            @"^(OpenAI\.ChatGPT(?:-Desktop)?)_\d+\.\d+\.\d+\.\d+_(?:x64|x86|arm64|neutral)_[A-Za-z0-9.-]*_2p2nqsd0c76g0$",
            RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
        if (!match.Success || manifestXml.Length > 262144) return null;
        try
        {
            using var reader = XmlReader.Create(new StringReader(manifestXml), new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
            var root = XDocument.Load(reader).Root;
            if (root is null) return null;
            var ns = root.Name.Namespace;
            if ((string?)root.Element(ns + "Identity")?.Attribute("Name") != match.Groups[1].Value) return null;
            var id = root.Element(ns + "Applications")?.Elements(ns + "Application")
                .Select(x => (string?)x.Attribute("Id"))
                .FirstOrDefault(x => x is not null && Regex.IsMatch(x, @"^[A-Za-z][A-Za-z0-9.]{0,100}$", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100)));
            return id is null ? null : match.Groups[1].Value + "_2p2nqsd0c76g0!" + id;
        }
        catch (XmlException) { return null; }
    }

    private static Target? Resolve(string id)
    {
        if (id == "chatgpt")
        {
            var appId = InstalledChatGpt();
            var explorer = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
            return appId is not null && File.Exists(explorer) ? new(explorer, appId) : new(ChatGptWebUrl);
        }
        var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        var programFilesX86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var candidates = id switch {
            "wechat" => new[] { @"F:\Weixin\Weixin.exe", Path.Combine(programFiles, "Tencent", "Weixin", "Weixin.exe"), Path.Combine(programFilesX86, "Tencent", "WeChat", "WeChat.exe"), Path.Combine(local, "Tencent", "Weixin", "Weixin.exe") },
            "netease" => new[] { @"F:\网易云音乐\cloudmusic.exe", Path.Combine(programFiles, "NetEase", "CloudMusic", "cloudmusic.exe"), Path.Combine(programFilesX86, "NetEase", "CloudMusic", "cloudmusic.exe") },
            "edge" => new[] { Path.Combine(programFilesX86, "Microsoft", "Edge", "Application", "msedge.exe"), Path.Combine(programFiles, "Microsoft", "Edge", "Application", "msedge.exe"), Path.Combine(local, "Microsoft", "Edge", "Application", "msedge.exe") },
            _ => throw new InvalidDataException("应用不在允许列表中。")
        };
        var names = id == "wechat" ? new[] { "Weixin.exe", "WeChat.exe" } : new[] { id == "edge" ? "msedge.exe" : "cloudmusic.exe" };
        foreach (var candidate in candidates.Concat(RegisteredPaths(names)))
            if (IsExecutablePath(id, candidate) && File.Exists(candidate)) return new(candidate);
        return null;
    }

    private static IEnumerable<string> RegisteredPaths(string[] names)
    {
        foreach (var hive in new[] { RegistryHive.CurrentUser, RegistryHive.LocalMachine })
        foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
        foreach (var name in names)
        {
            string? value = null;
            try
            {
                using var root = RegistryKey.OpenBaseKey(hive, view);
                using var key = root.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\App Paths\" + name);
                value = (key?.GetValue(null) as string)?.Trim();
                if (value?.Length >= 2 && value[0] == '"' && value[^1] == '"') value = value[1..^1];
            }
            catch (UnauthorizedAccessException) { }
            catch (System.Security.SecurityException) { }
            catch (IOException) { }
            if (value is not null) yield return value;
        }
    }

    private static string? InstalledChatGpt()
    {
        try
        {
            using var packages = Registry.CurrentUser.OpenSubKey(@"Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\Repository\Packages");
            if (packages is null) return null;
            var appsRoot = Path.GetFullPath(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "WindowsApps")) + Path.DirectorySeparatorChar;
            foreach (var package in packages.GetSubKeyNames().Where(x => x.StartsWith("OpenAI.ChatGPT", StringComparison.Ordinal)))
            {
                using var key = packages.OpenSubKey(package);
                if (key?.GetValue("PackageRootFolder") is not string path || !Path.IsPathFullyQualified(path) ||
                    !Path.GetFullPath(path).StartsWith(appsRoot, StringComparison.OrdinalIgnoreCase)) continue;
                var manifest = Path.Combine(path, "AppxManifest.xml");
                if (!File.Exists(manifest) || new FileInfo(manifest).Length > 262144) continue;
                var id = ChatGptAppId(package, File.ReadAllText(manifest));
                if (id is not null) return id;
            }
        }
        catch (UnauthorizedAccessException) { }
        catch (System.Security.SecurityException) { }
        catch (IOException) { }
        return null;
    }
}
