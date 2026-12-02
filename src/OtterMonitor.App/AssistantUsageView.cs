using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using OtterMonitor.Core;

namespace OtterMonitor.App;

public sealed record AssistantUsageRow(string Name, string Value, string Hint, string Tone)
{
    public string CompactValue { get; init; } = Value;
}

public partial class MainWindow
{
    public ObservableCollection<AssistantUsageRow> AssistantRows { get; } = [];
    public AssistantUsageRow? CodexUsageRow => settings.Visibility.Codex ? AssistantRows.FirstOrDefault(row => row.Name == "Codex") : null;
    public AssistantUsageRow? ClaudeUsageRow => settings.Visibility.Claude ? AssistantRows.FirstOrDefault(row => row.Name == "Claude Code") : null;
    private readonly CodexUsageClient codexUsage = new();
    private UsageSnapshot? codexQuota, claudeQuota;
    private UsageSnapshot? claudeDesktopQuota;
    private ClaudeUsageBrowser? claudeBrowser;
    private string? claudeDesktopError;
    private string claudeDesktopState = "pending";
    private DateTimeOffset nextClaudeStart;
    private bool usageScanning, usageReading, claudeConnected;
    private DateTimeOffset nextCodexRead;
    private DateTimeOffset nextCodexDiscovery;
    private string? codexExecutable;
    private string? codexUsageError;
    private ClaudeUsageInstaller ClaudeBridge => new(store.DirectoryPath, ClaudeUsageInstaller.DefaultSettingsFile, DataDirectory.Legacy);

    private async Task RefreshAssistantUsageAsync()
    {
        if (preview || closed || usageScanning) return;
        usageScanning = true;
        try
        {
            if (DateTimeOffset.UtcNow >= nextCodexDiscovery)
            {
                codexExecutable = await Task.Run(() => AssistantProcesses.FindCodexCli());
                nextCodexDiscovery = DateTimeOffset.UtcNow.AddMinutes(1);
            }
            if (closed) return;
            claudeConnected = settings.ClaudeUsageEnabled || ClaudeBridge.IsInstalled();
            if (settings.ClaudeUsageEnabled)
            {
                if (claudeBrowser is null && DateTimeOffset.UtcNow >= nextClaudeStart) await StartClaudeDesktopUsageAsync();
                claudeQuota = claudeDesktopQuota;
            }
            else claudeQuota = claudeConnected ? AssistantUsage.ReadClaude(ClaudeBridge.CachePath) : null;
            UpdateAssistantRows();
            if (codexExecutable is { } executable && !usageReading && DateTimeOffset.UtcNow >= nextCodexRead)
                _ = ReadCodexUsageAsync(executable);
        }
        catch (Exception) { /* Denied process/config reads must not interfere with port monitoring. */ }
        finally { usageScanning = false; }
    }

    private async Task ReadCodexUsageAsync(string executable)
    {
        usageReading = true;
        nextCodexRead = DateTimeOffset.UtcNow.AddMinutes(1);
        try { codexQuota = await codexUsage.ReadAsync(executable, telemetryStop.Token); codexUsageError = null; }
        catch (Exception ex) when (ex is IOException or System.Text.Json.JsonException or InvalidOperationException or OperationCanceledException or System.ComponentModel.Win32Exception)
        { codexUsageError = UiText.T("Kvoten kunde inte uppdateras. Kontrollera inloggningen i Codex. Nytt försök om en minut."); }
        finally { usageReading = false; if (!closed) UpdateAssistantRows(); }
    }

    private void UpdateAssistantRows()
    {
        var rows = new List<AssistantUsageRow>();
        rows.Add(UsageRow("Codex", codexQuota, codexUsageError ?? (codexExecutable is null ? UiText.T("Codex CLI saknas eller kunde inte hittas. Installera den lokala Codex-klienten.") : null), UiText.T("Läser kvot…")));
        {
            var row = UsageRow("Claude Code", claudeQuota, settings.ClaudeUsageEnabled ? claudeDesktopError : null,
                !claudeConnected ? UiText.T("Klicka för att koppla") : settings.ClaudeUsageEnabled ? claudeDesktopState switch
                { "login_required" => UiText.T("Logga in"), "paused" => UiText.T("Öppna användning"), "unreadable" => UiText.T("Kan inte läsa kvot"), _ => UiText.T("Läser kvot…") } : UiText.T("Väntar på svar…"),
                settings.ClaudeUsageEnabled || !claudeConnected ? UiText.T("Kvoten läses från kontots användningssida i Otter Monitors egen session ungefär varje minut, även när Claude och T3 är stängda. Klicka för att logga in eller uppdatera; använd samma konto som i T3 eller Claude.") : null);
            if (settings.ClaudeUsageEnabled && claudeQuota is null && claudeConnected && claudeDesktopState == "login_required")
                row = row with { Value = UiText.T("Logga in"), CompactValue = UiText.T("Logga in") };
            rows.Add(row);
        }
        if (!AssistantRows.SequenceEqual(rows)) { AssistantRows.Clear(); foreach (var row in rows) AssistantRows.Add(row); }
        LayoutAssistantUsage();
    }

    private static AssistantUsageRow UsageRow(string name, UsageSnapshot? snapshot, string? error, string waiting, string? source = null)
    {
        var now = DateTimeOffset.UtcNow;
        var windows = snapshot?.Windows ?? [];
        var stale = snapshot is not null && now - snapshot.ObservedAt > TimeSpan.FromMinutes(name == "Codex" ? 2 : 5);
        var multipleBuckets = windows.Select(window => window.Name).Distinct().Count() > 1;
        var value = windows.Count == 0 ? error is null ? snapshot is null ? waiting : UiText.T("Kvot saknas") : UiText.T("Kan inte läsa kvot")
            : string.Join(" · ", windows.Select(window => (multipleBuckets ? window.Name + " " : "") + window.Label(now))) + UiText.T(" kvar");
        if (windows.Count > 0 && (stale || error is not null)) value += UiText.T(" · äldre");
        var hint = name + UiText.T(" · abonnemangets kvot, delad över kontot.\n");
        if (snapshot is not null) hint += UiText.T("Senast mottaget ") + snapshot.ObservedAt.ToLocalTime().ToString("g") + ".\n";
        foreach (var window in windows)
            hint += $"{(multipleBuckets ? window.Name + " · " : "")}{window.Period}: " + (window.ResetsAt <= now ? UiText.T("återställningstid passerad, väntar på nytt värde")
                : UiText.F("{0:0.#}% kvar ({1:0.#}% anv\u00E4nt)", window.Remaining, window.UsedPercent))
                + (window.ResetsAt is { } reset ? UiText.F(". \u00C5terst\u00E4lls {0:ddd d MMM HH:mm}.", reset.ToLocalTime()) : UiText.T(". Återställningstid saknas.")) + "\n";
        hint += source ?? (name == "Codex" ? UiText.T("Läses ungefär varje minut även när Codex och T3 är stängda. Klicka för att uppdatera.")
            : UiText.T("Uppdateras via Claude Codes statusrad efter vanliga svar. Saknade kvoter visas inte som noll. Kräver ett konto som lämnar rate_limits. Klicka för kopplingsinformation."));
        if (stale) hint += UiText.T("\nÄldre avläsning; kan ha ändrats sedan dess.");
        if (error is not null) hint += "\n" + error;
        var valid = windows.Where(window => window.ResetsAt is null || window.ResetsAt > now).ToList();
        return new(name, value, hint.TrimEnd(), stale || error is not null || valid.Count == 0 ? "muted" : valid.Any(w => w.Remaining <= 10) ? "low" : "normal")
        {
            CompactValue = windows.Count == 0 ? value : string.Join(" · ", windows.Select(window => (multipleBuckets ? window.Name + " " : "") + window.Label(now)))
                + (stale || error is not null ? UiText.T(" · äldre") : "")
        };
    }

    private void LayoutAssistantUsage()
    {
        var anyVisible = CodexUsageRow is not null || ClaudeUsageRow is not null;
        UsageSection.Visibility = anyVisible ? Visibility.Visible : Visibility.Collapsed;
        UsageSection.Margin = new Thickness(0);
        CompactUsageBar.Visibility = Visibility.Visible;
        CompactCodexUsage.Visibility = CodexUsageRow is null ? Visibility.Collapsed : Visibility.Visible;
        CompactClaudeUsage.Visibility = ClaudeUsageRow is null ? Visibility.Collapsed : Visibility.Visible;
        UsageDivider.Visibility = CodexUsageRow is not null && ClaudeUsageRow is not null ? Visibility.Visible : Visibility.Collapsed;
        var both = CodexUsageRow is not null && ClaudeUsageRow is not null;
        Grid.SetColumn(CompactClaudeUsage, both ? 2 : 0);
        Grid.SetColumnSpan(CompactCodexUsage, both ? 1 : 3);
        Grid.SetColumnSpan(CompactClaudeUsage, both ? 1 : 3);
        Changed(nameof(CodexUsageRow)); Changed(nameof(ClaudeUsageRow));
        // Recover vertical space from section margins when quota rows are present.
        var extra = anyVisible ? 28 : 0;
        MinHeight = 196 + extra;
        // The cap belongs to the auto-sized compact window. Quota refreshes also
        // run while chat is open or the user has resized the monitor manually.
        DenseScroll.MaxHeight = SizeToContent == SizeToContent.Manual ? double.PositiveInfinity : 302 - extra;
    }

    private async void Usage_Click(object sender, RoutedEventArgs e)
    {
        if (preview || sender is not Button { DataContext: AssistantUsageRow row }) return;
        if (row.Name == "Codex")
        {
            if (!usageReading && codexExecutable is { } executable) await ReadCodexUsageAsync(executable);
            else if (!usageReading) Dialogs.Info(this, "Codex", row.Hint);
            return;
        }
        {
            try
            {
                nextClaudeStart = DateTimeOffset.MinValue;
                var previous = settings.ClaudeUsageEnabled; settings.ClaudeUsageEnabled = true;
                if (!Save()) { settings.ClaudeUsageEnabled = previous; return; }
                claudeConnected = true; await StartClaudeDesktopUsageAsync();
                if (claudeBrowser is null) throw new IOException(claudeDesktopError ?? UiText.T("Claude-sessionen kunde inte öppnas."));
                await claudeBrowser.ShowAsync(); UpdateAssistantRows();
            }
            catch (Exception ex) { Error(ex); }
        }
    }

    private async Task StartClaudeDesktopUsageAsync()
    {
        if (preview || closed || !settings.ClaudeUsageEnabled) return;
        try
        {
            claudeBrowser ??= new(store.DirectoryPath, value =>
            {
                if (closed || !settings.ClaudeUsageEnabled) return;
                claudeDesktopState = value.State;
                if (value.Snapshot is not null) claudeDesktopQuota = value.Snapshot;
                // Keep an older reading marked as such when the page needs login or cannot be read.
                claudeDesktopError = value.State is "ok" ? null : value.State == "login_required" ? UiText.T("Logga in i Claude-sessionen via kvotraden.")
                    : value.State == "paused" ? UiText.T("Öppna kontots användningssida via kvotraden.") : UiText.T("Claude-kvoten kunde inte läsas. Öppna kvotraden och kontrollera användningssidan.");
                claudeQuota = claudeDesktopQuota; UpdateAssistantRows();
            }, message =>
            {
                if (closed || message is null) return;
                claudeDesktopError = message; UpdateAssistantRows();
            }, () =>
            {
                settings.ClaudeUsageEnabled = false; Save(); claudeConnected = false;
                claudeDesktopQuota = claudeQuota = null; claudeDesktopError = null; claudeDesktopState = "pending";
                claudeBrowser = null; UpdateAssistantRows();
            });
            await claudeBrowser.StartAsync();
        }
        catch
        {
            claudeBrowser?.Dispose(); claudeBrowser = null; nextClaudeStart = DateTimeOffset.UtcNow.AddMinutes(1);
            UpdateAssistantRows();
        }
    }

    private void LoadUsagePreview()
    {
        AssistantRows.Clear();
        var now = DateTimeOffset.UtcNow;
        AssistantRows.Add(UsageRow("Codex", new(now, [new("codex", 36, 300, now.AddHours(2)), new("codex", 18, 10080, now.AddDays(4))]), null, ""));
        AssistantRows.Add(UsageRow("Claude Code", new(now, [new("Claude Code", 22, 300, now.AddHours(3)), new("Claude Code", 41, 10080, now.AddDays(2))]), null, ""));
        LayoutAssistantUsage();
    }

    private void VerifyAssistantUsage(Action<bool, string> check)
    {
        try
        {
            var now = DateTimeOffset.UtcNow;
            codexQuota = new(now, [new("codex", 19, 10080, now.AddDays(2))]);
            claudeQuota = new(now, [new("Claude Code", 50, 300, now.AddHours(1))]);
            claudeConnected = true;
            foreach (var compact in new[] { true })
            {
                ConfigureCompactWindow();
                {
                    UpdateAssistantRows(); UpdateLayout();
                    check(AssistantRows.Count == 2 && UsageSection.IsVisible
                        && AssistantRows.Any(row => row.Name == "Codex") && AssistantRows.Any(row => row.Name == "Claude Code"),
                        "Both account allowances remain visible without running assistant apps or a discovered CLI");
                    check(DenseScroll.ViewportHeight >= 132
                        && (!UsageSection.IsVisible || UsageSection.TranslatePoint(new Point(0, UsageSection.ActualHeight), this).Y <= ActualHeight),
                        $"{(compact ? "Compact" : "Standard")} reserves three port rows with {AssistantRows.Count} usage rows");
                    if (compact)
                    {
                        check(CompactCodexUsage.IsVisible && CompactClaudeUsage.IsVisible && UsageDivider.IsVisible,
                            "Both fixed footer slots stay visible independently of assistant process activity");
                    }
                }
                var buttons = RowVisuals<Button>(UsageSection).Where(button => button.IsVisible).ToList();
                check(buttons.Count == 2 && buttons.All(button =>
                {
                    var text = RowVisuals<TextBlock>(button).ToArray();
                    return text.Length == 2 && text[0].TranslatePoint(new Point(text[0].ActualWidth, 0), button).X
                        < text[1].TranslatePoint(new Point(0, 0), button).X && text[1].ActualWidth > 0;
                }), (compact ? "Compact" : "Standard") + " quota labels and values fit on separate ends of each row");
                if (compact)
                {
                    check(Math.Abs(CompactCodexUsage.TranslatePoint(new Point(0, 0), this).Y - CompactClaudeUsage.TranslatePoint(new Point(0, 0), this).Y) <= 1
                        && CompactUsageBar.ActualHeight == 27 && Grid.GetColumn(CompactCodexUsage) == 0 && Grid.GetColumn(CompactClaudeUsage) == 2,
                        "Codex and Claude share one 27-pixel footer row on opposite sides of the divider");
                    check(buttons.All(button =>
                    {
                        var origin = button.TranslatePoint(new Point(), CompactUsageBar);
                        var text = RowVisuals<TextBlock>(button).First();
                        return origin.Y >= 2 && origin.Y + button.ActualHeight <= CompactUsageBar.ActualHeight - 2
                            && text.TranslatePoint(new Point(), button).Y >= 3;
                    }), "Quota hover surfaces have outer spacing and vertical padding around their text");
                    SizeToContent = SizeToContent.Manual; Width = 720; Height = 820; UpdateLayout();
                    UpdateAssistantRows(); UpdateLayout();
                    check(double.IsPositiveInfinity(DenseScroll.MaxHeight) && DenseScroll.ViewportHeight > 302
                        && Math.Abs(DenseScroll.TranslatePoint(new Point(0, DenseScroll.ActualHeight), this).Y - UsageSection.TranslatePoint(new Point(), this).Y) <= 1,
                        "Quota updates preserve the full-height service viewport in a manually resized monitor without chat");
                    var footerY = UsageSection.TranslatePoint(new Point(0, 0), this).Y;
                    check(Math.Abs(UsageSection.TranslatePoint(new Point(0, UsageSection.ActualHeight), this).Y - (ActualHeight - 2)) <= 1,
                        "Compact usage footer stays at the bottom when the window is manually resized");
                    var start = DateTime.UtcNow;
                    nativePorts.AddRange(Enumerable.Range(13000, 40).Select((port, i) => new PortEntry(port, "127.0.0.1", 56600 + i, "node", "node", start)));
                    ApplyFilter(); UpdateLayout(); DenseScroll.ScrollToBottom(); UpdateLayout();
                    check(DenseScroll.VerticalOffset > 0 && Math.Abs(UsageSection.TranslatePoint(new Point(0, 0), this).Y - footerY) <= 1
                        && !RowVisuals<Border>(DenseScroll).Contains(UsageSection) && CompactCodexUsage.IsVisible && CompactClaudeUsage.IsVisible,
                        "Only ports scroll; both assistant values stay visible in the fixed footer");
                    nativePorts.RemoveAll(port => port.Pid >= 56600 && port.Pid < 56640); ApplyFilter(); DenseScroll.ScrollToTop();
                    Width = MinWidth; Height = MinHeight; UpdateLayout();
                    check(DenseScroll.ViewportHeight >= 132 && buttons.All(button => button.ActualWidth >= 130),
                        "Compact footer and three port rows still fit at the minimum width and height");
                }
            }
            var expired = UsageRow("Claude Code", new(now.AddHours(-1), [new("Claude Code", 0, 300, now.AddMinutes(-1))]), null, "");
            check(expired.Value.Contains("—") && expired.Value.Contains("äldre") && !expired.Value.Contains("100%"), "Expired and stale usage never invents freshly reset capacity");
            claudeQuota = null; claudeConnected = false; UpdateAssistantRows();
            check(ClaudeUsageRow is { Value: "Klicka för att koppla" } && ClaudeUsageRow.Hint.Contains("samma konto") && !ClaudeUsageRow.Hint.Contains("statusrad"),
                "Claude offers its own account connection without a running desktop app or CLI");
            var previousClaudeEnabled = settings.ClaudeUsageEnabled;
            settings.ClaudeUsageEnabled = true;
            claudeConnected = true; claudeDesktopState = "login_required"; claudeDesktopError = "Logga in"; UpdateAssistantRows();
            check(ClaudeUsageRow is { Value: "Logga in", CompactValue: "Logga in" }, "The desktop quota clearly requests sign-in without inventing usage");
            settings.ClaudeUsageEnabled = previousClaudeEnabled;
        }
        finally { codexQuota = claudeQuota = null; claudeDesktopError = null; claudeDesktopState = "pending"; ConfigureCompactWindow(); LoadUsagePreview(); UpdateLayout(); }
    }
}
