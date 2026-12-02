using System.Text.Json;

namespace OtterMonitor.Core;

public sealed class SettingsStore(string directory)
{
    public string DirectoryPath { get; } = directory;
    public string FilePath => Path.Combine(DirectoryPath, "settings.json");
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public Settings Load()
    {
        if (!File.Exists(FilePath)) return new Settings();
        var settings = JsonSerializer.Deserialize<Settings>(File.ReadAllText(FilePath)) ?? throw new InvalidDataException(UiText.T("Inställningsfilen är tom."));
        if (settings.Version != 1 || settings.QuickStarts is null || settings.QuickStarts.Any(q => q is null || q.Id == Guid.Empty || string.IsNullOrWhiteSpace(q.Name) || q.Directory is null || q.Command is null) || settings.QuickStarts.Select(q => q.Id).Distinct().Count() != settings.QuickStarts.Count)
            throw new InvalidDataException(UiText.T("Inställningsfilen har ett ogiltigt format eller en nyare version."));
        settings.Appearance = (settings.Appearance ?? new()).Normalize();
        settings.Visibility ??= new();
        settings.ProjectRoots = ServiceChatScope.NormalizeRoots(settings.ProjectRoots ?? []);
        settings.CommandAliases = (settings.CommandAliases ?? []).Where(alias => alias is not null && !string.IsNullOrWhiteSpace(alias.Name) && !string.IsNullOrWhiteSpace(alias.Directory)).ToList();
        if (!Enum.IsDefined(settings.ServiceChatModel)) settings.ServiceChatModel = ServiceModel.Jev;
        settings.ServiceChatHistory = (settings.ServiceChatHistory ?? []).Where(message => message is not null && message.Text is not null
            && (message.Actions is null || message.Actions.All(action => action is not null && Enum.IsDefined(action.Action)))).TakeLast(30).ToList();
        settings.CommandApprovals = (settings.CommandApprovals ?? []).Where(approval => approval is not null && !string.IsNullOrWhiteSpace(approval.Request)
            && approval.Target is { CanAutoStart: true } target && IsCommandTarget(target)).ToList();
        settings.CommandHistory = (settings.CommandHistory ?? []).Where(entry => entry is not null && entry.Id != Guid.Empty && !string.IsNullOrWhiteSpace(entry.Request)
            && Enum.IsDefined(entry.Status) && (entry.Target is null || IsCommandTarget(entry.Target))).DistinctBy(entry => entry.Id).Take(20).ToList();
        settings.Language = settings.Language == "sv" ? "sv" : "en";
        if (!Enum.IsDefined(settings.BrowserAddress)) settings.BrowserAddress = BrowserAddressMode.Localhost;
        return settings;
    }

    private static bool IsCommandTarget(CommandTarget target) => !string.IsNullOrWhiteSpace(target.Project) && !string.IsNullOrWhiteSpace(target.Directory)
        && !string.IsNullOrWhiteSpace(target.Script) && !string.IsNullOrWhiteSpace(target.Command);

    public void Save(Settings settings)
    {
        System.IO.Directory.CreateDirectory(DirectoryPath);
        var temp = FilePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temp, JsonSerializer.Serialize(settings, JsonOptions));
            if (File.Exists(FilePath)) File.Replace(temp, FilePath, FilePath + ".bak");
            else File.Move(temp, FilePath);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }
}
