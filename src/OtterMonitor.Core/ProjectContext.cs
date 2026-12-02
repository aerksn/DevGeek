using System.Text.Json;
using System.Text.RegularExpressions;

namespace OtterMonitor.Core;

public sealed record ProjectContext(string? PackageDescription, string[] Scripts, string[] Modules, string? ConfigTitle,
    int? DevPort, string? GitName, string? GitBranch)
{
    public static ProjectContext Read(string folder, JsonElement? manifest, IEnumerable<ProjectCommand> commands, IReadOnlyList<string>? allowedRoots = null)
    {
        var description = manifest is { } package && package.TryGetProperty("description", out var text) && text.ValueKind == JsonValueKind.String
            ? Limit(text.GetString(), 240) : null;
        var configPath = new[] { "nuxt.config.ts", "nuxt.config.js", "nuxt.config.mjs", "astro.config.mjs", "astro.config.ts", "next.config.js", "vite.config.ts" }
            .Select(name => Path.Combine(folder, name)).FirstOrDefault(File.Exists);
        var config = configPath is null ? "" : ReadText(configPath);
        var title = Regex.Match(config, """\btitle\s*:\s*['"]([^'"\r\n]{1,160})['"]""").Groups[1].Value;
        var portMatch = Regex.Match(config, @"\bdevServer\s*:\s*\{[^}]{0,300}?\bport\s*:\s*(\d{2,5})\b");
        int? port = portMatch.Success && int.TryParse(portMatch.Groups[1].Value, out var number) && number is > 0 and <= 65535 ? number : null;
        var modules = Regex.Matches(config, """['"]((?:@nuxt|@pinia|@vueuse|nuxt|@astrojs)[^'"\r\n]{0,80})['"]""")
            .Select(match => match.Groups[1].Value).Distinct().Take(20).ToArray();
        (string? gitName, string? branch) = (null, null);
        try { (gitName, branch) = ReadGit(folder, allowedRoots); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { }
        return new(description, commands.Select(command => command.Label).Take(40).ToArray(), modules,
            title.Length == 0 ? null : title, port, gitName, branch);
    }

    private static (string? Name, string? Branch) ReadGit(string folder, IReadOnlyList<string>? allowedRoots)
    {
        for (var directory = new DirectoryInfo(folder); directory is not null; directory = directory.Parent)
        {
            if (allowedRoots is not null && !ServiceChatScope.Includes(directory.FullName, allowedRoots)) break;
            var dotGit = Path.Combine(directory.FullName, ".git");
            string gitDirectory;
            if (Directory.Exists(dotGit)) gitDirectory = dotGit;
            else if (File.Exists(dotGit))
            {
                var location = ReadText(dotGit).Trim();
                if (!location.StartsWith("gitdir:", StringComparison.OrdinalIgnoreCase)) return (null, null);
                gitDirectory = Path.GetFullPath(location[7..].Trim(), directory.FullName);
            }
            else continue;
            if (allowedRoots is not null && !ServiceChatScope.Includes(gitDirectory, allowedRoots)) return (null, null);
            var common = ReadText(Path.Combine(gitDirectory, "commondir")).Trim();
            var configDirectory = common.Length == 0 ? gitDirectory : Path.GetFullPath(common, gitDirectory);
            if (allowedRoots is not null && !ServiceChatScope.Includes(configDirectory, allowedRoots)) return (null, null);
            var config = ReadText(Path.Combine(configDirectory, "config"));
            var origin = Regex.Match(config, """(?ms)^\[remote\s+"origin"\]\s*(.*?)(?=^\[|\z)""").Groups[1].Value;
            var remote = Regex.Match(origin, @"(?m)^\s*url\s*=\s*(.+)$").Groups[1].Value.Trim();
            var name = remote.Length == 0 ? directory.Name : remote.Split('?', '#')[0].TrimEnd('/').Split('/', '\\', ':')[^1];
            if (name.EndsWith(".git", StringComparison.OrdinalIgnoreCase)) name = name[..^4];
            var head = ReadText(Path.Combine(gitDirectory, "HEAD")).Trim();
            var branch = head.StartsWith("ref: refs/heads/", StringComparison.Ordinal) ? head[16..] : null;
            return (Limit(name, 100), Limit(branch, 120));
        }
        return (null, null);
    }

    private static string ReadText(string path)
    {
        try { return File.Exists(path) && new FileInfo(path).Length <= 100_000 ? File.ReadAllText(path) : ""; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return ""; }
    }
    private static string? Limit(string? text, int length) => text is { } value && value.Length > length ? value[..length] : text;
}
