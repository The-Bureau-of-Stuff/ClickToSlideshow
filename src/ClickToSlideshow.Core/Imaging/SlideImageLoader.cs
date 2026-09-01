using Microsoft.Graphics.Canvas;
using Windows.Graphics.Imaging;
using Windows.Storage;
using Windows.Storage.Streams;

namespace ClickToSlideshow.Core.Imaging;

/// <summary>
/// Decodes a source image for the render pipeline. Rotation is read separately from decode
/// (<see cref="DetectExifRotationDegreesAsync"/>) because Win2D's own bitmap decode does not
/// apply EXIF orientation — the caller stores the result on <see cref="Model.Slide.RotationDegrees"/>
/// once, at import time, and <see cref="Rendering.FrameComposer"/> applies it every frame.
/// </summary>
public static class SlideImageLoader
{
    public static async Task<CanvasBitmap> LoadBitmapAsync(ICanvasResourceCreator resourceCreator, string path)
    {
        StorageFile file = await StorageFile.GetFileFromPathAsync(path);
        using IRandomAccessStream stream = await file.OpenReadAsync();
        return await CanvasBitmap.LoadAsync(resourceCreator, stream);
    }

    public static async Task<int> DetectExifRotationDegreesAsync(string path)
    {
        StorageFile file = await StorageFile.GetFileFromPathAsync(path);
        using IRandomAccessStream stream = await file.OpenReadAsync();
        BitmapDecoder decoder = await BitmapDecoder.CreateAsync(stream);

        var properties = await decoder.BitmapProperties.GetPropertiesAsync(["System.Photo.Orientation"]);
        ushort exifOrientation = properties.TryGetValue("System.Photo.Orientation", out BitmapTypedValue value)
            && value.Value is ushort orientation
                ? orientation
                : (ushort)1;

        return NormalizeExifRotation(exifOrientation);
    }

    internal static int NormalizeExifRotation(ushort exifOrientation) => exifOrientation switch
    {
        6 => 90,
        3 => 180,
        8 => 270,
        _ => 0,
    };
}
