using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace PSDVpnPro.Desktop.Controls;

/// <summary>
/// Lightweight Canvas/Polyline live throughput graph for Download and Upload speeds (Mbps).
/// </summary>
public sealed class TrafficGraphControl : Border
{
    public static readonly DependencyProperty DownloadSamplesProperty =
        DependencyProperty.Register(
            nameof(DownloadSamples),
            typeof(IReadOnlyList<double>),
            typeof(TrafficGraphControl),
            new PropertyMetadata(null, OnSamplesChanged));

    public static readonly DependencyProperty UploadSamplesProperty =
        DependencyProperty.Register(
            nameof(UploadSamples),
            typeof(IReadOnlyList<double>),
            typeof(TrafficGraphControl),
            new PropertyMetadata(null, OnSamplesChanged));

    public static readonly DependencyProperty SampleTickProperty =
        DependencyProperty.Register(
            nameof(SampleTick),
            typeof(int),
            typeof(TrafficGraphControl),
            new PropertyMetadata(0, OnSamplesChanged));

    private readonly Canvas _canvas;
    private readonly Polyline _downloadLine;
    private readonly Polyline _uploadLine;
    private readonly TextBlock _scaleLabel;

    public TrafficGraphControl()
    {
        CornerRadius = new CornerRadius(6);
        BorderThickness = new Thickness(1);
        Padding = new Thickness(10);
        MinHeight = 150;
        SetResourceReference(BackgroundProperty, "SurfaceAltBrush");
        SetResourceReference(BorderBrushProperty, "BorderBrush");

        var rootGrid = new Grid();
        rootGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        rootGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var headerPanel = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
        var legendPanel = new StackPanel { Orientation = Orientation.Horizontal };
        DockPanel.SetDock(legendPanel, Dock.Left);

        legendPanel.Children.Add(CreateLegendDot("SuccessBrush"));
        legendPanel.Children.Add(new TextBlock
        {
            Text = "Download (Mbps)",
            Margin = new Thickness(6, 0, 14, 0),
            FontSize = 11.5
        });
        legendPanel.Children.Add(CreateLegendDot("AccentBrush"));
        legendPanel.Children.Add(new TextBlock
        {
            Text = "Upload (Mbps)",
            Margin = new Thickness(6, 0, 0, 0),
            FontSize = 11.5
        });

        _scaleLabel = new TextBlock
        {
            Text = "Peak: 10.0 Mbps",
            FontSize = 11.5,
            HorizontalAlignment = HorizontalAlignment.Right
        };
        _scaleLabel.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
        DockPanel.SetDock(_scaleLabel, Dock.Right);

        headerPanel.Children.Add(legendPanel);
        headerPanel.Children.Add(_scaleLabel);
        Grid.SetRow(headerPanel, 0);

        _canvas = new Canvas
        {
            ClipToBounds = true,
            MinHeight = 110
        };

        _downloadLine = new Polyline
        {
            StrokeThickness = 2.2,
            StrokeLineJoin = PenLineJoin.Round
        };
        _downloadLine.SetResourceReference(Shape.StrokeProperty, "SuccessBrush");

        _uploadLine = new Polyline
        {
            StrokeThickness = 1.8,
            StrokeLineJoin = PenLineJoin.Round
        };
        _uploadLine.SetResourceReference(Shape.StrokeProperty, "AccentBrush");

        _canvas.Children.Add(_downloadLine);
        _canvas.Children.Add(_uploadLine);
        _canvas.SizeChanged += (_, _) => Redraw();

        Grid.SetRow(_canvas, 1);
        rootGrid.Children.Add(headerPanel);
        rootGrid.Children.Add(_canvas);

        Child = rootGrid;
    }

    public IReadOnlyList<double>? DownloadSamples
    {
        get => (IReadOnlyList<double>?)GetValue(DownloadSamplesProperty);
        set => SetValue(DownloadSamplesProperty, value);
    }

    public IReadOnlyList<double>? UploadSamples
    {
        get => (IReadOnlyList<double>?)GetValue(UploadSamplesProperty);
        set => SetValue(UploadSamplesProperty, value);
    }

    public int SampleTick
    {
        get => (int)GetValue(SampleTickProperty);
        set => SetValue(SampleTickProperty, value);
    }

    private static UIElement CreateLegendDot(string brushKey)
    {
        var rect = new Rectangle
        {
            Width = 10,
            Height = 10,
            RadiusX = 2,
            RadiusY = 2,
            VerticalAlignment = VerticalAlignment.Center
        };
        rect.SetResourceReference(Shape.FillProperty, brushKey);
        return rect;
    }

    private static void OnSamplesChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is TrafficGraphControl control)
        {
            control.Redraw();
        }
    }

    private void Redraw()
    {
        double width = _canvas.ActualWidth;
        double height = _canvas.ActualHeight;
        if (width <= 4 || height <= 4)
        {
            return;
        }

        // Remove old grid lines while preserving the two polylines.
        for (int i = _canvas.Children.Count - 1; i >= 0; i--)
        {
            if (_canvas.Children[i] is Line)
            {
                _canvas.Children.RemoveAt(i);
            }
        }

        for (int row = 1; row <= 3; row++)
        {
            double y = height * row / 4.0;
            var gridLine = new Line
            {
                X1 = 0,
                X2 = width,
                Y1 = y,
                Y2 = y,
                StrokeThickness = 0.7,
                StrokeDashArray = new DoubleCollection { 3, 3 },
                Opacity = 0.45
            };
            gridLine.SetResourceReference(Shape.StrokeProperty, "BorderBrush");
            _canvas.Children.Insert(0, gridLine);
        }

        IReadOnlyList<double> down = DownloadSamples ?? Array.Empty<double>();
        IReadOnlyList<double> up = UploadSamples ?? Array.Empty<double>();

        double maxDown = down.Count > 0 ? down.Max() : 0;
        double maxUp = up.Count > 0 ? up.Max() : 0;
        double maxVal = Math.Max(10.0, Math.Ceiling(Math.Max(maxDown, maxUp) * 1.15));
        _scaleLabel.Text = $"Scale: {maxVal:0.0} Mbps";

        _downloadLine.Points = BuildPoints(down, width, height, maxVal);
        _uploadLine.Points = BuildPoints(up, width, height, maxVal);
    }

    private static PointCollection BuildPoints(IReadOnlyList<double> samples, double width, double height, double maxVal)
    {
        var points = new PointCollection();
        if (samples.Count == 0)
        {
            return points;
        }

        int count = samples.Count;
        double stepX = count > 1 ? width / (count - 1) : width;

        for (int i = 0; i < count; i++)
        {
            double x = count > 1 ? i * stepX : width;
            double normalized = Math.Clamp(samples[i] / maxVal, 0.0, 1.0);
            double y = height - (normalized * (height - 6)) - 3;
            points.Add(new Point(x, y));
        }

        return points;
    }
}
