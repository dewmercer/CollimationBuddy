// windows/CollimationBuddy.App/Views/HelpView.xaml.cs
// Purpose:
//   The help topics.
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

using CollimationBuddy.ViewModels;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;

namespace CollimationBuddy.App.Views;

/// <summary>The help, shown in a dialog: one section for each topic.</summary>
public sealed partial class HelpView : UserControl
{
    /// <summary>Creates the help, with the first topic open.</summary>
    public HelpView()
    {
        InitializeComponent();
        foreach (HelpTopic topic in HelpContent.Topics)
        {
            var text = new StackPanel { Spacing = 12 };
            foreach (string paragraph in topic.Paragraphs) text.Children.Add(Paragraph(paragraph));
            Topics.Children.Add(new Expander
            {
                Header = topic.Title, Content = text, HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch, IsExpanded = Topics.Children.Count == 0,
            });
        }
    }

    /// <summary>Shows a paragraph with its bold words.</summary>
    /// <param name="paragraph">The paragraph.</param>
    /// <returns>The element.</returns>
    private static TextBlock Paragraph(string paragraph)
    {
        var block = new TextBlock { Style = (Style)Application.Current.Resources["BodyText"], IsTextSelectionEnabled = true };
        foreach (HelpRun run in HelpMarkup.Split(paragraph))
            block.Inlines.Add(new Run { Text = run.Text, FontWeight = run.IsBold ? FontWeights.SemiBold : FontWeights.Normal });
        return block;
    }
}
