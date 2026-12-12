using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using AXamlIDE.Models;
using AXamlIDE.ViewModels;
using RemoteInput = Avalonia.Remote.Protocol.Input;
using AXamlIDE.Shell;

namespace AXamlIDE.Views;

/// <summary>
/// The pixels half of the preview: shows the frame, sizes the image, and owns zoom /
/// fit-to-viewport / Ctrl+wheel, all of which need this control's bounds and render scaling.
/// DataContext must be the tab's own PreviewPaneViewModel (set once by DocumentView).
///
/// Zoom: the drop-down picks a preset (or a fit mode); you can also type a value, and Ctrl+wheel moves it
/// <see cref="WheelStepPercent"/> points per notch. The choice is remembered per file by the view model.
/// </summary>
public partial class PreviewPaneView : UserControl
{
    private const double WheelStepPercent = 5;
    private const double MinZoomPercent = 10;
    private const double MaxZoomPercent = 800;
    private const string DefaultZoom = "100%";

    private readonly DispatcherTimer _previewFitTimer = new() { Interval = TimeSpan.FromMilliseconds(250) };

    // Wheel and typed zoom changes are applied after a short pause, so a fast wheel doesn't flood the host.
    private readonly DispatcherTimer _zoomApplyTimer = new() { Interval = TimeSpan.FromMilliseconds(120) };

    private PreviewPaneViewModel? _viewModel;
    private string _zoom = DefaultZoom;     // the current choice: "137%", "Fit All", "Fit to Width"
    private double _wheelRemainder;         // smooth-scrolling touchpads send fractions of a notch
    private bool _settingZoomBox;
    private bool _selectPress;              // the left button went down to select an element, not on the page

    public PreviewPaneView()
    {
        InitializeComponent();

        _previewFitTimer.Tick += OnPreviewFitTimer;
        _zoomApplyTimer.Tick += (_, _) =>
        {
            _zoomApplyTimer.Stop();
            ApplyZoomAsync().Forget();
        };
        PreviewZoomComboBox.SelectionChanged += OnPreviewZoomSelectionChanged;
        PreviewZoomComboBox.KeyDown += OnPreviewZoomKeyDown;
        PreviewZoomComboBox.LostFocus += (_, _) => CommitTypedZoom();
        PreviewThemeComboBox.SelectionChanged += OnPreviewThemeSelectionChanged;
        PreviewViewport.SizeChanged += OnPreviewViewportSizeChanged;

        PreviewImage.PointerMoved += OnPreviewPointerMoved;
        PreviewImage.PointerPressed += OnPreviewPointerPressed;
        PreviewImage.PointerReleased += OnPreviewPointerReleased;
        PreviewImage.PointerExited += (_, _) =>
        {
            _viewModel?.HoverAt(null);
            _viewModel?.SendInputAsync(new RemoteInput.PointerMovedEventMessage { X = -1, Y = -1 });
        };

        PreviewImage.PointerWheelChanged += (_, e) =>
        {
            if (e.KeyModifiers == KeyModifiers.Control || _viewModel is null || PreviewImage.Source is null)
                return;   // zoom: left to OnPointerWheelChanged on the viewport
            var p = ToPagePoint(e);
            _viewModel.SendInputAsync(new RemoteInput.ScrollEventMessage
            {
                X = p.X,
                Y = p.Y,
                DeltaX = e.Delta.X,
                DeltaY = e.Delta.Y,
                Modifiers = ToRemoteModifiers(e.KeyModifiers, e.GetCurrentPoint(PreviewImage).Properties),
            }).Forget();
            e.Handled = true;   // so the outer ScrollViewer doesn't move the picture too
        };

        // Ctrl+wheel zooms the preview. handledEventsToo: the ScrollViewer marks wheel
        // events handled before they bubble up to the viewport.
        PreviewViewport.AddHandler(PointerWheelChangedEvent, OnPointerWheelChanged,
            RoutingStrategies.Bubble, handledEventsToo: true);

        DataContextChanged += OnDataContextChanged;
        DetachedFromVisualTree += (_, _) => _previewFitTimer.Stop();
    }

    private static RemoteInput.MouseButton ToRemoteButton(PointerUpdateKind kind) => kind switch
    {
        PointerUpdateKind.LeftButtonPressed => RemoteInput.MouseButton.Left,
        PointerUpdateKind.RightButtonPressed => RemoteInput.MouseButton.Right,
        PointerUpdateKind.MiddleButtonPressed => RemoteInput.MouseButton.Middle,
        _ => RemoteInput.MouseButton.None,
    };

    private static RemoteInput.MouseButton ToRemoteButton(MouseButton button) => button switch
    {
        MouseButton.Left => RemoteInput.MouseButton.Left,
        MouseButton.Right => RemoteInput.MouseButton.Right,
        MouseButton.Middle => RemoteInput.MouseButton.Middle,
        _ => RemoteInput.MouseButton.None,
    };


    private static RemoteInput.InputModifiers[]? ToRemoteModifiers(KeyModifiers keys, PointerPointProperties props)
    {
        var result = new List<RemoteInput.InputModifiers>();

        if (keys.HasFlag(KeyModifiers.Alt))
            result.Add(RemoteInput.InputModifiers.Alt);
        if (keys.HasFlag(KeyModifiers.Control))
            result.Add(RemoteInput.InputModifiers.Control);
        if (keys.HasFlag(KeyModifiers.Shift))
            result.Add(RemoteInput.InputModifiers.Shift);
        if (keys.HasFlag(KeyModifiers.Meta))
            result.Add(RemoteInput.InputModifiers.Windows);
        if (props.IsLeftButtonPressed)
            result.Add(RemoteInput.InputModifiers.LeftMouseButton);
        if (props.IsRightButtonPressed)
            result.Add(RemoteInput.InputModifiers.RightMouseButton);
        if (props.IsMiddleButtonPressed)
            result.Add(RemoteInput.InputModifiers.MiddleMouseButton);

        return [.. result];
    }

    // ------------------------------------------------------- mouse: the page's, or click-to-code's

    private void OnPreviewPointerMoved(object? sender, PointerEventArgs e)
    {
        if (_viewModel is { IsSelectMode: true } && PreviewImage.Source is not null)
            _viewModel.HoverAt(ToPagePoint(e));
        else
            SendPointer(e, new RemoteInput.PointerMovedEventMessage());
    }

    /// <summary>In select mode, or with Ctrl, a left click goes to the element's code instead of the page.</summary>
    private void OnPreviewPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        var properties = e.GetCurrentPoint(PreviewImage).Properties;
        if (_viewModel is not null && PreviewImage.Source is not null && properties.IsLeftButtonPressed
            && (_viewModel.IsSelectMode || e.KeyModifiers == KeyModifiers.Control))
        {
            _selectPress = true;
            e.Handled = true;
            _viewModel.SelectAtAsync(ToPagePoint(e)).Forget();
            return;
        }
        SendPointer(e, new RemoteInput.PointerPressedEventMessage { Button = ToRemoteButton(properties.PointerUpdateKind) });
    }

    private void OnPreviewPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (_selectPress)
        {
            _selectPress = false;   // the page never saw the press, so it doesn't get the release either
            e.Handled = true;
            return;
        }
        SendPointer(e, new RemoteInput.PointerReleasedEventMessage { Button = ToRemoteButton(e.InitialPressMouseButton) });
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(PreviewPaneViewModel.IsSelectMode) && _viewModel is { IsSelectMode: true })
            _viewModel.SendInputAsync(new RemoteInput.PointerMovedEventMessage { X = -1, Y = -1 }).Forget();   // the page's hover ends
        if (e.PropertyName is nameof(PreviewPaneViewModel.SelectedBounds) or nameof(PreviewPaneViewModel.HoverBounds)
            or nameof(PreviewPaneViewModel.IsSelectMode))
            UpdateOutlines();
    }

    /// <summary>The outlines are in the page's coordinates; the picture is the page at the zoom.</summary>
    private void UpdateOutlines()
    {
        var shown = PreviewImage.Source is not null && _viewModel is not null;
        var zoom = _viewModel is null ? 1 : _viewModel.Scaling / GetPreviewRenderScaling();
        Place(SelectedOutline, shown ? _viewModel!.SelectedBounds : null, zoom);
        Place(HoverOutline, shown && _viewModel!.IsSelectMode ? _viewModel.HoverBounds : null, zoom);

        static void Place(Rectangle outline, Rect? bounds, double zoom)
        {
            outline.IsVisible = bounds is not null;
            if (bounds is not { } b)
                return;
            Canvas.SetLeft(outline, b.X * zoom);
            Canvas.SetTop(outline, b.Y * zoom);
            outline.Width = Math.Max(b.Width * zoom, 1);
            outline.Height = Math.Max(b.Height * zoom, 1);
        }
    }

    private void SendPointer(PointerEventArgs e, RemoteInput.PointerEventMessageBase message)
    {
        if (_viewModel is null || PreviewImage.Source is null)
            return;
        var p = ToPagePoint(e);
        message.X = p.X;
        message.Y = p.Y;
        message.Modifiers = ToRemoteModifiers(e.KeyModifiers, e.GetCurrentPoint(PreviewImage).Properties);
        _viewModel.SendInputAsync(message).Forget();
    }

    private Point ToPagePoint(PointerEventArgs e)
    {
        var p = e.GetPosition(PreviewImage);
        var zoom = _viewModel!.Scaling / GetPreviewRenderScaling();
        return new Point(p.X / zoom, p.Y / zoom);
    }

    private void OnDataContextChanged(object? sender, EventArgs e)
    {
        if (_viewModel is not null)
        {
            _viewModel.FrameChanged -= OnFrameChanged;
            _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
        }

        _viewModel = DataContext as PreviewPaneViewModel;

        if (_viewModel is not null)
        {
            _viewModel.FrameChanged += OnFrameChanged;
            _viewModel.PropertyChanged += OnViewModelPropertyChanged;
            _viewModel.SelectedTheme = GetComboBoxSelection(PreviewThemeComboBox) ?? "No theme";

            // Catch up with the frame it may already have, and the zoom chosen for the file.
            OnFrameChanged(_viewModel.CurrentFrame);
            SetZoom(_viewModel.Zoom ?? DefaultZoom, remember: false);
            _zoomApplyTimer.Stop();
            ApplyZoomAsync().Forget();
        }
    }

    // A new frame from the designer host, or null to clear. Already on the UI thread.
    // Sized in device pixels / render scaling, so one frame pixel is one screen pixel (Stretch="Fill").
    private void OnFrameChanged(RawImageData? frame)
    {
        PreviewImage.Source = frame;
        UpdateOutlines();

        if (frame is null)
        {
            _previewFitTimer.Stop();
            PreviewImage.Width = double.NaN;
            PreviewImage.Height = double.NaN;
            return;
        }

        var renderScaling = GetPreviewRenderScaling();
        PreviewImage.Width = frame.Width / renderScaling;
        PreviewImage.Height = frame.Height / renderScaling;

        if (IsFitZoom(_zoom))
            QueuePreviewFit();
    }

    // ---------------------------------------------------------------- zoom input

    private void OnPointerWheelChanged(object? sender, PointerWheelEventArgs e)
    {
        if (e.KeyModifiers != KeyModifiers.Control)
            return;
        e.Handled = true;

        _wheelRemainder += e.Delta.Y;
        var notches = Math.Truncate(_wheelRemainder);
        if (notches == 0)
            return;
        _wheelRemainder -= notches;

        var percent = Math.Clamp(Math.Round(CurrentZoomPercent() + notches * WheelStepPercent),
            MinZoomPercent, MaxZoomPercent);
        SetZoom(FormatPercent(percent));
        _zoomApplyTimer.Stop();
        _zoomApplyTimer.Start();
    }

    private void OnPreviewZoomSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_settingZoomBox || GetComboBoxSelection(PreviewZoomComboBox) is not { } choice)
            return;

        SetZoom(choice);
        _zoomApplyTimer.Stop();
        ApplyZoomAsync().Forget();
    }

    private void OnPreviewZoomKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter)
            return;
        CommitTypedZoom();
        e.Handled = true;
    }

    /// <summary>A value typed into the zoom box ("137", "137%").</summary>
    private void CommitTypedZoom()
    {
        if (_settingZoomBox || PreviewZoomComboBox.Text is not { } text || text == _zoom)
            return;
        if (!TryParsePercent(text, out var percent))
        {
            SetZoom(_zoom, remember: false);   // put the last good value back
            return;
        }

        SetZoom(FormatPercent(Math.Clamp(percent, MinZoomPercent, MaxZoomPercent)));
        _zoomApplyTimer.Stop();
        ApplyZoomAsync().Forget();
    }

    /// <summary>Show a zoom choice in the box (selecting the preset if it is one) and remember it for the file.</summary>
    private void SetZoom(string zoom, bool remember = true)
    {
        _zoom = zoom;
        _settingZoomBox = true;
        try
        {
            PreviewZoomComboBox.SelectedItem = PreviewZoomComboBox.Items.OfType<ComboBoxItem>()
                .FirstOrDefault(item => string.Equals(item.Content?.ToString(), zoom, StringComparison.Ordinal));
            PreviewZoomComboBox.Text = zoom;
        }
        finally
        {
            _settingZoomBox = false;
        }

        if (remember && _viewModel is not null)
            _viewModel.Zoom = zoom;
    }

    // ---------------------------------------------------------------- applying it

    private async Task ApplyZoomAsync()
    {
        if (_viewModel is null)
            return;

        double zoom;
        if (IsFitZoom(_zoom))
        {
            if (PreviewImage.Source is not RawImageData frame
                || PreviewViewport.Bounds.Width <= 0
                || PreviewViewport.Bounds.Height <= 0)
                return;

            var baseWidth = frame.Width / _viewModel.Scaling;
            var baseHeight = frame.Height / _viewModel.Scaling;
            var widthScale = PreviewViewport.Bounds.Width / baseWidth;
            zoom = _zoom == "Fit to Width"
                ? widthScale
                : Math.Min(widthScale, PreviewViewport.Bounds.Height / baseHeight);
            zoom = Math.Round(Math.Clamp(zoom, MinZoomPercent / 100, MaxZoomPercent / 100), 2, MidpointRounding.ToEven);
            // Without a design size the page re-measures at each zoom and its width drifts a pixel or two,
            // so chasing an exact fit flips between two zooms forever. Only refit for a real change.
            var shown = _viewModel.Scaling / GetPreviewRenderScaling();
            if (Math.Abs(zoom - shown) / shown < 0.02)
                return;

        }
        else if (TryParsePercent(_zoom, out var percent))
        {
            zoom = percent / 100;
        }
        else
        {
            return;
        }

        // The view model reports failures to the status line.
        await _viewModel.SetScalingAsync(zoom * GetPreviewRenderScaling());
    }

    /// <summary>The zoom actually shown, in percent (for fit modes, what the fit worked out to).</summary>
    private double CurrentZoomPercent()
        => TryParsePercent(_zoom, out var percent)
            ? percent
            : Math.Round((_viewModel?.Scaling ?? 1) / GetPreviewRenderScaling() * 100);

    private void OnPreviewViewportSizeChanged(object? sender, SizeChangedEventArgs e)
    {
        if (IsFitZoom(_zoom))
            QueuePreviewFit();
    }

    private void QueuePreviewFit()
    {
        _previewFitTimer.Stop();
        _previewFitTimer.Start();
    }

    private void OnPreviewFitTimer(object? sender, EventArgs e)
    {
        _previewFitTimer.Stop();
        if (IsFitZoom(_zoom))
            ApplyZoomAsync().Forget();
    }

    // --------------------------------------------------------------- theme

    // The view model owns the theme wrapping; this just hands it the ComboBox selection.
    private void OnPreviewThemeSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_viewModel is not null)
            _viewModel.SelectedTheme = GetComboBoxSelection(PreviewThemeComboBox) ?? "No theme";
    }

    // ------------------------------------------------------------- helpers

    private static bool IsFitZoom(string zoom) => zoom is "Fit All" or "Fit to Width";

    private static string FormatPercent(double percent)
        => percent.ToString("0.##", CultureInfo.InvariantCulture) + "%";

    private static bool TryParsePercent(string text, out double percent)
        => double.TryParse(text.Trim().TrimEnd('%'), NumberStyles.Number, CultureInfo.InvariantCulture, out percent)
           && percent > 0;

    private static string? GetComboBoxSelection(ComboBox comboBox)
        => (comboBox.SelectedItem as ComboBoxItem)?.Content?.ToString();

    private double GetPreviewRenderScaling()
        => TopLevel.GetTopLevel(this)?.RenderScaling ?? 1;
}
