using System.Runtime.CompilerServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Park.Core.Models;

namespace Park.App.Views;

// A virtualized picker still owns the original item and selected value. Only its text is replaced.
public sealed partial class TranslatedChoice : Grid
{
    internal sealed record CueLabel(string Text, string Prefix, bool Translate);
    private sealed record Option(string Original, string? Local);
    private static readonly ConditionalWeakTable<FeedChoice, Option> Options = new();
    internal static DataTemplate Template => (DataTemplate)Application.Current.Resources["ParkTranslatedChoice"];

    internal static FeedChoice Label(FeedChoice row, string? local, bool isDynamic, string fallback)
    {
        var displayed = row with { Label = local ?? fallback };
        if (isDynamic) Options.Add(displayed, new(row.Label, local));
        return displayed;
    }

    public TranslatedChoice()
    {
        var label = new TextBlock { TextWrapping = TextWrapping.Wrap, MaxLines = 2, TextTrimming = TextTrimming.CharacterEllipsis };
        Children.Add(label);
        DataContextChanged += (_, args) =>
        {
            var titles = DiscoveryTitles.Shared;
            titles.Unbind(label);
            switch (args.NewValue)
            {
                case FeedChoice choice:
                    label.Text = choice.Label;
                    if (Options.TryGetValue(choice, out var option))
                        titles.BindTag(label, option.Original, "", option.Local);
                    break;
                case WorkItem work:
                    titles.SetText(label, work.Title);
                    break;
                case CueLabel cue when cue.Translate:
                    titles.SetText(label, cue.Text, cue.Prefix);
                    break;
                case CueLabel cue:
                    label.Text = cue.Prefix + cue.Text;
                    break;
                default:
                    label.Text = "";
                    break;
            }
        };
    }
}
