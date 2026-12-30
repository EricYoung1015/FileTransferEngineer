using Microsoft.Maui.Graphics.Platform;
using IImage = Microsoft.Maui.Graphics.IImage;
using RectF = Microsoft.Maui.Graphics.RectF;
using Color = Microsoft.Maui.Graphics.Color;

#if ANDROID
using Android.Graphics;
#endif

namespace FileManager.Maui.Views;

public sealed class ImagePreviewView : ContentView, IDrawable
{
    private const int MaximumDecodeDimension = 2560;
    private readonly GraphicsView _canvas;
    private readonly Label _message;
    private readonly Label _zoomLabel;
    private readonly Button _zoomOutButton;
    private readonly Button _zoomInButton;
    private IImage? _image;
    private float _zoom = 1f;
    private float _panX;
    private float _panY;
    private double _lastPanX;
    private double _lastPanY;

    public ImagePreviewView()
    {
        _canvas = new GraphicsView
        {
            Drawable = this,
            IsVisible = false,
            BackgroundColor = Color.FromArgb("#e5e8ec")
        };
        var pan = new PanGestureRecognizer();
        pan.PanUpdated += OnPanUpdated;
        _canvas.GestureRecognizers.Add(pan);
        _message = new Label
        {
            IsVisible = false,
            Margin = 24,
            HorizontalTextAlignment = TextAlignment.Center,
            VerticalTextAlignment = TextAlignment.Center
        };
        _zoomLabel = new Label
        {
            HorizontalOptions = LayoutOptions.Center,
            VerticalOptions = LayoutOptions.Center,
            FontAttributes = FontAttributes.Bold
        };
        _zoomOutButton = CreateButton("－", () => SetZoom(_zoom - 0.25f));
        _zoomInButton = CreateButton("＋", () => SetZoom(_zoom + 0.25f));
        var controls = new Grid
        {
            ColumnDefinitions =
            {
                new ColumnDefinition(GridLength.Star),
                new ColumnDefinition(GridLength.Auto),
                new ColumnDefinition(GridLength.Auto)
            },
            ColumnSpacing = 6,
            Padding = new Thickness(8, 5),
            BackgroundColor = Color.FromArgb("#f8f9fb")
        };
        controls.Add(_zoomLabel, 0);
        controls.Add(_zoomOutButton, 1);
        controls.Add(_zoomInButton, 2);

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

    public Task OpenAsync(string path, CancellationToken cancellationToken)
    {
        return Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            var image = Decode(path);
            cancellationToken.ThrowIfCancellationRequested();
            MainThread.BeginInvokeOnMainThread(() =>
            {
                _image?.Dispose();
                _image = image;
                _zoom = 1f;
                _panX = 0;
                _panY = 0;
                _canvas.IsVisible = true;
                UpdateControls();
                _canvas.Invalidate();
            });
        }, cancellationToken);
    }

    public void Draw(ICanvas canvas, RectF dirtyRect)
    {
        canvas.FillColor = Color.FromArgb("#e5e8ec");
        canvas.FillRectangle(dirtyRect);
        if (_image is null)
        {
            return;
        }

        var availableWidth = Math.Max(1, dirtyRect.Width - 24);
        var availableHeight = Math.Max(1, dirtyRect.Height - 24);
        var fit = Math.Min(availableWidth / _image.Width, availableHeight / _image.Height);
        var width = _image.Width * fit * _zoom;
        var height = _image.Height * fit * _zoom;
        var horizontalRange = Math.Max(0, (width - dirtyRect.Width + 24) / 2);
        var verticalRange = Math.Max(0, (height - dirtyRect.Height + 24) / 2);
        _panX = Math.Clamp(_panX, -horizontalRange, horizontalRange);
        _panY = Math.Clamp(_panY, -verticalRange, verticalRange);
        canvas.DrawImage(
            _image,
            (dirtyRect.Width - width) / 2 + _panX,
            (dirtyRect.Height - height) / 2 + _panY,
            width,
            height);
    }

    private static IImage Decode(string path)
    {
#if ANDROID
        var bounds = new BitmapFactory.Options
        {
            InJustDecodeBounds = true
        };
        BitmapFactory.DecodeFile(path, bounds);
        var sampleSize = 1;
        while (Math.Max(bounds.OutWidth, bounds.OutHeight) / sampleSize > MaximumDecodeDimension)
        {
            sampleSize *= 2;
        }

        var options = new BitmapFactory.Options
        {
            InSampleSize = sampleSize,
            InPreferredConfig = Bitmap.Config.Argb8888
        };
        var decoded = BitmapFactory.DecodeFile(path, options)
            ?? throw new InvalidDataException("图片无法解码。");
        var bitmap = ApplyExifRotation(path, decoded);
        if (!ReferenceEquals(bitmap, decoded))
        {
            decoded.Recycle();
            decoded.Dispose();
        }

        using var bitmapLease = bitmap;
        using var output = new MemoryStream();
        if (!bitmap.Compress(Bitmap.CompressFormat.Png!, 100, output))
        {
            throw new InvalidDataException("图片无法显示。");
        }

        output.Position = 0;
        return PlatformImage.FromStream(output)
            ?? throw new InvalidDataException("图片无法显示。");
#else
        using var input = File.OpenRead(path);
        return PlatformImage.FromStream(input)
            ?? throw new InvalidDataException("图片无法显示。");
#endif
    }

#if ANDROID
    private static Bitmap ApplyExifRotation(string path, Bitmap bitmap)
    {
        if (!OperatingSystem.IsAndroidVersionAtLeast(24))
        {
            return bitmap;
        }

        try
        {
            using var exif = new Android.Media.ExifInterface(path);
            var orientation = exif.GetAttributeInt(
                Android.Media.ExifInterface.TagOrientation,
                (int)Android.Media.Orientation.Normal);
            var rotation = orientation switch
            {
                (int)Android.Media.Orientation.Rotate90 => 90f,
                (int)Android.Media.Orientation.Rotate180 => 180f,
                (int)Android.Media.Orientation.Rotate270 => 270f,
                _ => 0f
            };
            if (rotation == 0f)
            {
                return bitmap;
            }

            using var matrix = new Matrix();
            matrix.PostRotate(rotation);
            return Bitmap.CreateBitmap(
                bitmap,
                0,
                0,
                bitmap.Width,
                bitmap.Height,
                matrix,
                true) ?? bitmap;
        }
        catch (Java.Lang.Exception)
        {
            return bitmap;
        }
    }
#endif

    private void SetZoom(float zoom)
    {
        _zoom = Math.Clamp(zoom, 0.5f, 3f);
        UpdateControls();
        _canvas.Invalidate();
    }

    private void UpdateControls()
    {
        _zoomLabel.Text = $"缩放 {_zoom * 100:0}%";
        _zoomOutButton.IsEnabled = _zoom > 0.5f;
        _zoomInButton.IsEnabled = _zoom < 3f;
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

    public void ShowMessage(string message)
    {
        _message.Text = message;
        _message.IsVisible = true;
        _canvas.IsVisible = false;
    }

    protected override void OnHandlerChanging(HandlerChangingEventArgs args)
    {
        if (args.NewHandler is null)
        {
            _image?.Dispose();
            _image = null;
        }

        base.OnHandlerChanging(args);
    }

    private static Button CreateButton(string text, Action action)
    {
        var button = new Button
        {
            Text = text,
            Padding = new Thickness(14, 5),
            MinimumHeightRequest = 40,
            CornerRadius = 8
        };
        button.Clicked += (_, _) => action();
        return button;
    }
}

