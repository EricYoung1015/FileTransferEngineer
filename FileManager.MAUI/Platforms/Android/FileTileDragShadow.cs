#if ANDROID
using Android.Graphics;
using Android.Views;
using AColor = Android.Graphics.Color;
using APaint = Android.Graphics.Paint;
using APaintFlags = Android.Graphics.PaintFlags;
using APath = Android.Graphics.Path;
using APoint = Android.Graphics.Point;
using ARect = Android.Graphics.Rect;
using ARectF = Android.Graphics.RectF;
using AView = Android.Views.View;

namespace FileManager.Maui.Platforms.Android;

internal sealed class FileTileDragShadow : AView.DragShadowBuilder
{
    private const float PreviewScale = 1.05f;
    private const float PreviewRotationDegrees = -2f;
    private readonly Bitmap _preview;
    private readonly APoint _touchPoint;

    private FileTileDragShadow(Bitmap preview, APoint touchPoint)
    {
        _preview = preview;
        _touchPoint = touchPoint;
    }

    public static FileTileDragShadow Create(
        AView sourceTile,
        bool isDarkTheme,
        float density,
        float touchX)
    {
        var sourceWidth = Math.Max(1, sourceTile.Width);
        var sourceHeight = Math.Max(1, sourceTile.Height);

        using var sourceSnapshot = Bitmap.CreateBitmap(
            sourceWidth,
            sourceHeight,
            Bitmap.Config.Argb8888!);
        using var snapshotCanvas = new Canvas(sourceSnapshot);
        sourceTile.Draw(snapshotCanvas);

        var padding = 24f * density;
        var cardWidth = sourceWidth * PreviewScale;
        var cardHeight = sourceHeight * PreviewScale;
        var bitmapWidth = (int)Math.Ceiling(cardWidth + padding * 2);
        var bitmapHeight = (int)Math.Ceiling(cardHeight + padding * 2);
        var preview = Bitmap.CreateBitmap(
            bitmapWidth,
            bitmapHeight,
            Bitmap.Config.Argb8888!);
        using var canvas = new Canvas(preview);

        var cardLeft = padding;
        var cardTop = padding;
        var cardRight = cardLeft + cardWidth;
        var cardBottom = cardTop + cardHeight;
        var cornerRadius = 21f * density;

        canvas.Save();
        canvas.Rotate(
            PreviewRotationDegrees,
            bitmapWidth / 2f,
            bitmapHeight / 2f);

        using (var shadowPaint = new APaint(APaintFlags.AntiAlias))
        {
            shadowPaint.SetStyle(APaint.Style.Fill);
            shadowPaint.Color = AColor.Argb(62, 0, 0, 0);
            shadowPaint.SetShadowLayer(
                13f * density,
                0,
                9f * density,
                AColor.Argb(118, 0, 0, 0));
            canvas.DrawRoundRect(
                cardLeft,
                cardTop,
                cardRight,
                cardBottom,
                cornerRadius,
                cornerRadius,
                shadowPaint);
        }

        using (var cardPaint = new APaint(APaintFlags.AntiAlias))
        {
            cardPaint.SetStyle(APaint.Style.Fill);
            cardPaint.Color = isDarkTheme
                ? AColor.ParseColor("#27272B")
                : AColor.White;
            canvas.DrawRoundRect(
                cardLeft,
                cardTop,
                cardRight,
                cardBottom,
                cornerRadius,
                cornerRadius,
                cardPaint);
        }

        using (var clipPath = new APath())
        using (var sourceRect = new ARect(0, 0, sourceWidth, sourceHeight))
        using (var destinationRect = new ARectF(
                   cardLeft,
                   cardTop,
                   cardRight,
                   cardBottom))
        using (var snapshotPaint = new APaint(
                   APaintFlags.AntiAlias | APaintFlags.FilterBitmap))
        using (var borderPaint = new APaint(APaintFlags.AntiAlias))
        {
            clipPath.AddRoundRect(destinationRect, cornerRadius, cornerRadius, APath.Direction.Cw!);
            canvas.Save();
            canvas.ClipPath(clipPath);
            snapshotPaint.Alpha = 246;
            canvas.DrawBitmap(
                sourceSnapshot,
                sourceRect,
                destinationRect,
                snapshotPaint);
            canvas.Restore();

            borderPaint.SetStyle(APaint.Style.Stroke);
            borderPaint.StrokeWidth = 1.25f * density;
            borderPaint.Color = isDarkTheme
                ? AColor.Argb(170, 10, 132, 255)
                : AColor.Argb(145, 0, 122, 255);
            canvas.DrawRoundRect(
                cardLeft,
                cardTop,
                cardRight,
                cardBottom,
                cornerRadius,
                cornerRadius,
                borderPaint);
        }

        canvas.Restore();

        var horizontalRatio = Math.Clamp(touchX / sourceWidth, 0f, 1f);
        const float verticalRatio = 0.22f;
        var touchPoint = new APoint(
            (int)MathF.Round(cardLeft + cardWidth * horizontalRatio),
            (int)MathF.Round(cardTop + cardHeight * verticalRatio));

        return new FileTileDragShadow(preview, touchPoint);
    }

    public override void OnProvideShadowMetrics(APoint? outShadowSize, APoint? outShadowTouchPoint)
    {
        outShadowSize?.Set(_preview.Width, _preview.Height);
        outShadowTouchPoint?.Set(_touchPoint.X, _touchPoint.Y);
    }

    public override void OnDrawShadow(Canvas? canvas)
    {
        if (canvas is null || _preview.IsRecycled)
        {
            return;
        }

        canvas.DrawBitmap(_preview, 0, 0, null);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && !_preview.IsRecycled)
        {
            _preview.Recycle();
            _preview.Dispose();
        }

        base.Dispose(disposing);
    }
}
#endif
