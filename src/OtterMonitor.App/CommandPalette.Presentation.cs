using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using ShapePath = System.Windows.Shapes.Path;

namespace OtterMonitor.App;

internal partial class CommandPalette
{
    private void ClearProposals()
    {
        Proposals.Children.Clear();
        ProposalSummary.Visibility = Visibility.Collapsed;
    }

    private Border ActionCard(StackPanel rows) => new()
    {
        Background = Brush("CardBrush"), BorderBrush = Brush("LineBrush"), BorderThickness = new(1),
        CornerRadius = new(10), Padding = new(12,4,12,10), Margin = new(0,9,0,5), Child = rows
    };

    private void AddRowDivider(StackPanel rows)
    {
        if (rows.Children.Count > 0) rows.Children.Add(new Border { Height = 1, Background = Brush("DividerBrush"), Margin = new(0,4,0,4) });
    }

    private StackPanel ActionRow(ServiceChatAction action, Func<Task>? run = null)
    {
        var row = new StackPanel { Margin = new(0,10,0,8) };
        var heading = new DockPanel { LastChildFill = true };
        FrameworkElement verb;
        if (run is null)
        {
            var color = Brush(action.Succeeded ? "GoodBrush" : "RoseBrush");
            var result = new StackPanel { Orientation = Orientation.Horizontal, Margin = new(8,3,0,0), VerticalAlignment = VerticalAlignment.Top };
            result.Children.Add(Glyph(action.Succeeded ? "ActionCheckGlyph" : "ActionErrorGlyph", color));
            result.Children.Add(new TextBlock { Text = ResultCaption(action), FontSize = 10, Foreground = color, Margin = new(5,0,0,0) });
            verb = result;
        }
        else
        {
            var color = Brush(action.Action == ServiceAction.Stop ? "RoseBrush" : "AccentBrush");
            var button = new Button
            {
                Content = ActionContent(action.Action, ServiceChat.ActionLabel(action.Action), color),
                Style = (Style)FindResource("ServiceActionButton"), Foreground = color, Margin = new(8,-2,0,0), Tag = action, VerticalAlignment = VerticalAlignment.Top
            };
            AutomationProperties.SetName(button, ServiceChat.ActionLabel(action.Action) + " " + action.Name);
            button.Click += async (_, _) => await run();
            verb = button;
        }
        DockPanel.SetDock(verb, Dock.Right);
        heading.Children.Add(verb);
        var title = new Grid { Margin = new(0,3,0,0) };
        title.ColumnDefinitions.Add(new() { Width = new(24) });
        title.ColumnDefinitions.Add(new());
        var serviceIcon = new ContentControl
        {
            Content = new { action.ServiceIcon, ServiceLabel = RuntimeLabel(action.ServiceIcon) },
            ContentTemplate = (DataTemplate)FindResource("ServiceIconTemplate"), Width = 16, Height = 16,
            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, Tag = "service-icon"
        };
        title.Children.Add(serviceIcon);
        var name = new TextBlock { Text = action.Name, FontSize = 11.5, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap };
        Grid.SetColumn(name, 1); title.Children.Add(name); heading.Children.Add(title); row.Children.Add(heading);
        if (!string.IsNullOrEmpty(action.Location))
            row.Children.Add(new TextBlock { Text = action.Location, FontSize = 10, Foreground = Brush("MutedBrush"), TextWrapping = TextWrapping.Wrap, Margin = new(24,4,0,0) });
        row.Children.Add(new TextBlock
        {
            Text = action.Command, FontSize = 10.5, FontFamily = new("Cascadia Mono, Consolas"), Foreground = Brush("MutedBrush"),
            TextWrapping = TextWrapping.Wrap, Margin = new(24,7,0,0), Tag = "service-command"
        });
        row.Children.Add(new Border
        {
            Background = Brush("CardBrush"), CornerRadius = new(4), Padding = new(6,3,6,3), Margin = new(24,6,0,0), HorizontalAlignment = HorizontalAlignment.Left,
            Child = new TextBlock { Text = action.Ports, FontSize = 10, Foreground = Brush("AccentBrush"), TextWrapping = TextWrapping.Wrap, Tag = "service-ports" }
        });
        if (action.Result.Length > 0 && action.Result != UiText.T("Klart"))
            row.Children.Add(new TextBlock { Text = action.Result, FontSize = 10.5, Foreground = Brush(action.Succeeded ? "MutedBrush" : "RoseBrush"), TextWrapping = TextWrapping.Wrap, Margin = new(24,6,0,0) });
        return row;
    }

    private StackPanel ActionContent(ServiceAction action, string label, Brush color, string? iconKey = null)
    {
        var content = new StackPanel { Orientation = Orientation.Horizontal };
        var key = action switch
        {
            ServiceAction.Stop => "ActionStopGlyph", ServiceAction.Restart => "ActionRestartGlyph", ServiceAction.Pause => "ActionPauseGlyph",
            ServiceAction.Resume => "ActionResumeGlyph", _ => "ActionStartGlyph"
        };
        content.Children.Add(Glyph(iconKey ?? key, color));
        content.Children.Add(new TextBlock { Text = label, FontSize = 10.5, FontWeight = FontWeights.SemiBold, Margin = new(6,0,0,0), VerticalAlignment = VerticalAlignment.Center });
        return content;
    }

    private ShapePath Glyph(string key, Brush color) => new()
    {
        Data = (Geometry)FindResource(key), Stroke = color, StrokeThickness = 1.5, StrokeStartLineCap = PenLineCap.Round,
        StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round, Width = 12, Height = 12, Stretch = Stretch.Uniform,
        VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false
    };

    internal static string BatchCaption(ServicePlan plan)
    {
        var actions = plan.Changes.Select(change => change.Action).Distinct().ToArray();
        var format = actions.Length != 1 ? "Utför {0} åtgärder" : actions[0] switch
        {
            ServiceAction.Start => "Starta {0} tjänster", ServiceAction.Stop => "Stoppa {0} tjänster", ServiceAction.Restart => "Starta om {0} tjänster",
            ServiceAction.Pause => "Pausa {0} tjänster", ServiceAction.Resume => "Återuppta {0} tjänster", _ => "Utför {0} åtgärder"
        };
        return UiText.F(format, plan.Changes.Count);
    }

    private static string ResultCaption(ServiceChatAction action) => UiText.T(!action.Succeeded ? "Misslyckades" : action.Action switch
    {
        ServiceAction.Stop => "Stoppad", ServiceAction.Restart => "Omstartad", ServiceAction.Pause => "Pausad", ServiceAction.Resume => "Återupptagen", _ => "Startad"
    });

    private static string RuntimeLabel(string icon) => icon switch { "node" => "Node", "docker" => "Docker", "bun" => "Bun", "dotnet" => ".NET", "python" => "Python", _ => "TCP" };
}
