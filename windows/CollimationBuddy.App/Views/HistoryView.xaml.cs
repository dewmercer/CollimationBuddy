// windows/CollimationBuddy.App/Views/HistoryView.xaml.cs
// Purpose:
//   How far off the telescope was at each session.
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

using CollimationBuddy.App.Themes;
using CollimationBuddy.Core;
using CollimationBuddy.ViewModels;
using CollimationBuddy.ViewModels.Drawing;
using CollimationBuddy.ViewModels.Panels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Shapes;
using System.Globalization;
using System.Runtime.InteropServices.WindowsRuntime;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace CollimationBuddy.App.Views;

/// <summary>The history, shown in a dialog.</summary>
public sealed partial class HistoryView : UserControl
{
    /// <summary>The sessions in the chart now.</summary>
    private IReadOnlyList<HistoryPoint>? drawn;

    /// <summary>Creates the history.</summary>
    /// <param name="session">The session it shows.</param>
    public HistoryView(ScopeSession session)
    {
        History = new HistoryViewModel(session);
        InitializeComponent();
        History.PropertyChanged += (_, _) => DrawChart();
        ActualThemeChanged += (_, _) =>
        {
            drawn = null;
            DrawChart();
        };
        DrawChart();
    }

    /// <summary>What the history shows.</summary>
    internal HistoryViewModel History { get; }

    /// <summary>Draws the chart: one line with a dot for each session, which says its value when pointed at.</summary>
    private void DrawChart()
    {
        if (drawn == History.Chart) return;
        drawn = History.Chart;
        Chart.Children.Clear();
        HistoryChart? chart = HistoryChart.Build(drawn, Chart.Width, Chart.Height);
        ChartPanel.Visibility = Show.If(chart is not null);
        if (chart is null) return;
        TopLabel.Text = chart.Maximum.ToString("0", CultureInfo.CurrentCulture) + "%";
        FirstDate.Text = DateOf(drawn[0]);
        LastDate.Text = DateOf(drawn[^1]);

        var ink = new SolidColorBrush(NightTheme.Now(new Rgba(255, 255, 255)));
        var faint = new SolidColorBrush(NightTheme.Now(new Rgba(255, 255, 255, 40)));
        for (int i = 0; i <= 2; i++)
            Chart.Children.Add(new Line { X2 = Chart.Width, Y1 = i * Chart.Height / 2, Y2 = i * Chart.Height / 2, Stroke = faint, StrokeThickness = 1 });
        var points = new PointCollection();
        foreach (Point2 p in chart.Points) points.Add(new Windows.Foundation.Point(p.X, p.Y));
        Chart.Children.Add(new Polyline { Points = points, Stroke = ink, StrokeThickness = 2, StrokeLineJoin = PenLineJoin.Round });
        for (int i = 0; i < drawn.Count; i++)
        {
            // The dot sits in a larger clear area, which is easier to point at.
            var place = new Grid { Width = 24, Height = 24, Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent) };
            place.Children.Add(new Ellipse { Width = 8, Height = 8, Fill = ink });
            Canvas.SetLeft(place, chart.Points[i].X - 12);
            Canvas.SetTop(place, chart.Points[i].Y - 12);
            ToolTipService.SetToolTip(place, new ToolTip
            {
                Content = $"{Display.Percent(drawn[i].Percent / 100)} · {DateOf(drawn[i])}", RequestedTheme = NightTheme.Current,
            });
            Chart.Children.Add(place);
        }
    }

    /// <summary>The date of a session.</summary>
    /// <param name="point">The session.</param>
    /// <returns>The date in the user's format.</returns>
    private static string DateOf(HistoryPoint point) => point.Date.ToLocalTime().ToString("d", CultureInfo.CurrentCulture);

    /// <summary>A session's row is on screen.</summary>
    /// <param name="sender">The row.</param>
    /// <param name="e">Unused.</param>
    private void OnRowLoaded(object sender, RoutedEventArgs e)
    {
        var row = (Expander)sender;
        if (row.DataContext is HistoryRow session) AutomationProperties.SetName(row, $"{session.Date}, {session.Readings}, {session.Status}");
    }

    /// <summary>Hides the seeing when it was not measured.</summary>
    /// <param name="sender">The element.</param>
    /// <param name="e">Unused.</param>
    private void OnSeeingLoaded(object sender, RoutedEventArgs e) => Show.RowText(sender, (((FrameworkElement)sender).DataContext as HistoryRow)?.Seeing);

    /// <summary>Hides the "After" side of a session that was not finished.</summary>
    /// <param name="sender">The element.</param>
    /// <param name="e">Unused.</param>
    private void OnAfterLoaded(object sender, RoutedEventArgs e) => Show.RowText(sender, (((FrameworkElement)sender).DataContext as HistoryRow)?.After);

    /// <summary>Hides the seeing at the end when it was not measured.</summary>
    /// <param name="sender">The element.</param>
    /// <param name="e">Unused.</param>
    private void OnSeeingAfterLoaded(object sender, RoutedEventArgs e) => Show.RowText(sender, (((FrameworkElement)sender).DataContext as HistoryRow)?.SeeingAfter);

    /// <summary>A session is opened: loads its pictures.</summary>
    /// <param name="sender">The row.</param>
    /// <param name="args">Unused.</param>
    private async void OnExpanding(Expander sender, ExpanderExpandingEventArgs args)
    {
        if (sender.DataContext is not HistoryRow row || sender.Content is not DependencyObject content) return;
        foreach (Image image in Images(content))
        {
            if (image.Source is not null) continue;
            try
            {
                if (await History.PictureAsync(row, after: (string)image.Tag == "after") is { } file) image.Source = await DecodeAsync(file);
            }
            catch (Exception e) when (e is not OutOfMemoryException) { } // a damaged picture is left out
        }
    }

    /// <summary>The pictures in a row, whether or not it is on screen yet.</summary>
    /// <param name="element">Where to look.</param>
    /// <returns>The pictures.</returns>
    private static IEnumerable<Image> Images(DependencyObject element) => element switch
    {
        Image image => new[] { image },
        Panel panel => panel.Children.SelectMany(Images),
        _ => Enumerable.Empty<Image>(),
    };

    /// <summary>Makes a picture for the screen, red at night like the live one.</summary>
    /// <param name="file">The JPEG file.</param>
    /// <returns>The bitmap.</returns>
    private static async Task<WriteableBitmap> DecodeAsync(byte[] file)
    {
        using var stream = new InMemoryRandomAccessStream();
        await stream.WriteAsync(file.AsBuffer());
        stream.Seek(0);
        BitmapDecoder decoder = await BitmapDecoder.CreateAsync(stream);
        PixelDataProvider data = await decoder.GetPixelDataAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore, new BitmapTransform(),
            ExifOrientationMode.IgnoreExifOrientation, ColorManagementMode.DoNotColorManage);
        byte[] pixels = data.DetachPixelData();
        var gray = new byte[pixels.Length / 4];
        for (int i = 0; i < gray.Length; i++) gray[i] = pixels[4 * i];
        PicturePixels.Fill(new LumaImage((int)decoder.PixelWidth, (int)decoder.PixelHeight, gray), NightTheme.IsNight, pixels);
        var bitmap = new WriteableBitmap((int)decoder.PixelWidth, (int)decoder.PixelHeight);
        pixels.CopyTo(bitmap.PixelBuffer);
        return bitmap;
    }

    /// <summary>The user confirmed a deletion.</summary>
    /// <param name="sender">The button in the question.</param>
    /// <param name="e">Unused.</param>
    private void OnDelete(object sender, RoutedEventArgs e) => History.DeleteCommand.Execute(((Button)sender).DataContext as HistoryRow);
}
