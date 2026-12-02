namespace OtterMonitor.Core;

public static class ServiceChatScope
{
    public static List<string> NormalizeRoots(IEnumerable<string> roots)
    {
        var result = new List<string>();
        foreach (var root in roots)
        {
            if (string.IsNullOrWhiteSpace(root) || !Path.IsPathFullyQualified(root)) continue;
            try { result.Add(Path.TrimEndingDirectorySeparator(Path.GetFullPath(root))); }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { }
        }
        return result.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    public static bool Includes(string? directory, IEnumerable<string> roots)
    {
        if (string.IsNullOrWhiteSpace(directory) || !Path.IsPathFullyQualified(directory)) return false;
        try
        {
            var path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory));
            return NormalizeRoots(roots).Any(root => path.Equals(root, StringComparison.OrdinalIgnoreCase)
                || path.StartsWith(Path.EndsInDirectorySeparator(root) ? root : root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { return false; }
    }
}
