using Microsoft.Maui.Graphics.Platform;
using IImage = Microsoft.Maui.Graphics.IImage;
using RectF = Microsoft.Maui.Graphics.RectF;
using Color = Microsoft.Maui.Graphics.Color;

#if ANDROID
using Android.Graphics;
using Android.Graphics.Pdf;
using Android.OS;
#endif

namespace FileManager.Maui.Views;

public sealed class PdfPreviewView : ContentView, IDrawable
{
    private readonly GraphicsView _canvas;
    private readonly Label _pageLabel;
    private readonly Button _previousButton;
    private readonly Button _nextButton;
    private readonly Button _zoomOutButton;
    private readonly Button _zoomInButton;
    private readonly Label _message;
    private IImage? _pageImage;
#if ANDROID
    private int _pageWidth;
    private int _pageHeight;
#endif
    private int _pageNumber = 0;
    private float _zoom = 1f;
    private float _panX;
    private float _panY;
    private double _lastPanX;
    private double _lastPanY;

#if ANDROID
    private ParcelFileDescriptor? _descriptor;
    private PdfRenderer? _renderer;
#endif

    public PdfPreviewView()
    {
        _canvas = new GraphicsView
        {
            Drawable = this,
            BackgroundColor = Color.FromArgb("#e5e8ec"),
            IsVisible = false
        };
        var pan = new PanGestureRecognizer();
        pan.PanUpdated += OnPanUpdated;
        _canvas.GestureRecognizers.Add(pan);
        _pageLabel = new Label
        {
            HorizontalOptions = LayoutOptions.Center,
            VerticalOptions = LayoutOptions.Center,
            FontAttributes = FontAttributes.Bold
        };
        _message = new Label
        {
            IsVisible = false,
            HorizontalTextAlignment = TextAlignment.Center,
            VerticalTextAlignment = TextAlignment.Center,
            Margin = 24
        };
        _previousButton = CreateButton("上一页", () => GoToPage(_pageNumber - 1));
        _nextButton = CreateButton("下一页", () => GoToPage(_pageNumber + 1));
        _zoomOutButton = CreateButton("－", () => SetZoom(_zoom - 0.25f));
        _zoomInButton = CreateButton("＋", () => SetZoom(_zoom + 0.25f));

        var controls = new Grid
        {
            ColumnDefinitions =
            {
                new ColumnDefinition(GridLength.Auto),
                new ColumnDefinition(GridLength.Star),
                new ColumnDefinition(GridLength.Auto),
                new ColumnDefinition(GridLength.Auto),
                new ColumnDefinition(GridLength.Auto)
            },
            ColumnSpacing = 6,
            Padding = new Thickness(8, 5),
            BackgroundColor = Color.FromArgb("#f8f9fb")
        };
        controls.Add(_previousButton, 0);
        controls.Add(_pageLabel, 1);
        controls.Add(_nextButton, 2);
        controls.Add(_zoomOutButton, 3);
        controls.Add(_zoomInButton, 4);

        var root = new Grid
        {
            RowDefinitions =
            {
                new RowDefinition(GridLength.Star),
                new RowDefinition(GridLength.Auto)
            }
        };
        root.Add(_canvas);
        root.Add(_message);
        root.Add(controls, 0, 1);
        Content = root;
        SizeChanged += (_, _) => _canvas.Invalidate();
    }

    public async Task OpenAsync(string path, CancellationToken cancellationToken)
    {
#if ANDROID
        await Task.Yield();
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            _descriptor = ParcelFileDescriptor.Open(
                new Java.IO.File(path),
                ParcelFileMode.ReadOnly)
                ?? throw new Java.IO.IOException("无法读取 PDF 文件。");
            _renderer = new PdfRenderer(_descriptor);
            if (_renderer.PageCount <= 0)
            {
                ShowMessage("这个 PDF 没有可显示的页面。");
                return;
            }

            _pageNumber = 0;
            _zoom = 1f;
            _panX = 0;
            _panY = 0;
            _canvas.IsVisible = true;
            UpdateControls();
            _canvas.Invalidate();
        }
        catch (Java.Lang.Exception)
        {
            ShowMessage("PDF 无法打开。它可能已损坏或受到密码保护。");
        }
#else
        await Task.CompletedTask;
        ShowMessage("当前平台暂不支持应用内 PDF 预览，请使用其他应用打开。");
#endif
    }

    public void Draw(ICanvas canvas, RectF dirtyRect)
    {
        canvas.FillColor = Color.FromArgb("#e5e8ec");
        canvas.FillRectangle(dirtyRect);
#if ANDROID
        if (_renderer is null || _pageNumber < 0 || _pageNumber >= _renderer.PageCount)
        {
            return;
        }

        EnsurePageImage();
        if (_pageImage is null || _pageWidth == 0 || _pageHeight == 0)
        {
            return;
        }

        var availableWidth = Math.Max(1, dirtyRect.Width - 24);
        var availableHeight = Math.Max(1, dirtyRect.Height - 24);
        var fit = Math.Min(availableWidth / _pageWidth, availableHeight / _pageHeight);
        var width = _pageWidth * fit * _zoom;
        var height = _pageHeight * fit * _zoom;
        var horizontalRange = Math.Max(0, (width - dirtyRect.Width + 24) / 2);
        var verticalRange = Math.Max(0, (height - dirtyRect.Height + 24) / 2);
        _panX = Math.Clamp(_panX, -horizontalRange, horizontalRange);
        _panY = Math.Clamp(_panY, -verticalRange, verticalRange);
        var x = (dirtyRect.Width - width) / 2 + _panX;
        var y = (dirtyRect.Height - height) / 2 + _panY;

        canvas.FillColor = Colors.White;
        canvas.FillRectangle(x - 1, y - 1, width + 2, height + 2);
        canvas.DrawImage(_pageImage, x, y, width, height);
#endif
    }

    private void GoToPage(int pageNumber)
    {
#if ANDROID
        if (_renderer is null)
        {
            return;
        }

        var target = Math.Clamp(pageNumber, 0, _renderer.PageCount - 1);
        if (target == _pageNumber)
        {
            return;
        }

        DisposePageImage();
        _pageNumber = target;
        _panX = 0;
        _panY = 0;
        UpdateControls();
        _canvas.Invalidate();
#endif
    }

    private void SetZoom(float zoom)
    {
        _zoom = Math.Clamp(zoom, 0.5f, 3f);
        UpdateControls();
        _canvas.Invalidate();
    }

    private void OnPanUpdated(object? sender, PanUpdatedEventArgs eventArgs)
    {
        if (eventArgs.StatusType == GestureStatus.Started)
        {
            _lastPanX = 0;
            _lastPanY = 0;
            return;
        }

        if (eventArgs.StatusType != GestureStatus.Running)
        {
            return;
        }

        _panX += (float)(eventArgs.TotalX - _lastPanX);
        _panY += (float)(eventArgs.TotalY - _lastPanY);
        _lastPanX = eventArgs.TotalX;
        _lastPanY = eventArgs.TotalY;
        _canvas.Invalidate();
    }

    private void UpdateControls()
    {
#if ANDROID
        var count = _renderer?.PageCount ?? 0;
        _pageLabel.Text = count == 0 ? string.Empty : $"{_pageNumber + 1} / {count}  ·  {_zoom * 100:0}%";
        _previousButton.IsEnabled = _pageNumber > 0;
        _nextButton.IsEnabled = _pageNumber + 1 < count;
        _zoomOutButton.IsEnabled = _zoom > 0.5f;
        _zoomInButton.IsEnabled = _zoom < 3f;
#endif
    }

#if ANDROID
    private void EnsurePageImage()
    {
        if (_pageImage is not null || _renderer is null)
        {
            return;
        }

        try
        {
            using var page = _renderer.OpenPage(_pageNumber);
            var scale = Math.Min(2f, 1440f / Math.Max(1, Math.Max(page.Width, page.Height)));
            var pixelWidth = Math.Max(1, (int)Math.Ceiling(page.Width * scale));
            var pixelHeight = Math.Max(1, (int)Math.Ceiling(page.Height * scale));
            using var bitmap = Bitmap.CreateBitmap(
                pixelWidth,
                pixelHeight,
                Bitmap.Config.Argb8888!)!;
            bitmap.EraseColor(Android.Graphics.Color.White);
            page.Render(
                bitmap,
                null,
                null,
                PdfRenderMode.ForDisplay);
            using var png = new MemoryStream();
            if (!bitmap.Compress(Bitmap.CompressFormat.Png!, 100, png))
            {
                return;
            }

            png.Position = 0;
            _pageImage = PlatformImage.FromStream(png);
            _pageWidth = page.Width;
            _pageHeight = page.Height;
        }
        catch (Java.Lang.Exception)
        {
            ShowMessage("这一页无法显示，请尝试用其他应用打开。");
        }
    }

    private void DisposePageImage()
    {
        _pageImage?.Dispose();
        _pageImage = null;
    }

    protected override void OnHandlerChanging(HandlerChangingEventArgs args)
    {
        if (args.NewHandler is null)
        {
            DisposePageImage();
            _renderer?.Dispose();
            _renderer = null;
            _descriptor?.Dispose();
            _descriptor = null;
        }

        base.OnHandlerChanging(args);
    }
#else
    private void DisposePageImage()
    {
        _pageImage?.Dispose();
        _pageImage = null;
    }
#endif

    private void ShowMessage(string message)
    {
        _message.Text = message;
        _message.IsVisible = true;
        _canvas.IsVisible = false;
    }

    private static Button CreateButton(string text, Action action)
    {
        var button = new Button
        {
            Text = text,
            Padding = new Thickness(10, 5),
            MinimumHeightRequest = 40,
            FontSize = 13,
            CornerRadius = 8
        };
        button.Clicked += (_, _) => action();
        return button;
    }
}

