using ClickToSlideshow.Core.Model;
using Windows.Media.MediaProperties;

namespace ClickToSlideshow.Core.Video;

/// <summary>Shared by both encode passes so the video-only render and the final mux never disagree on target quality.</summary>
internal static class ResolutionQuality
{
    public static VideoEncodingQuality Resolve(Resolution resolution) => resolution switch
    {
        Resolution.HD1080p => VideoEncodingQuality.HD1080p,
        Resolution.UHD2160p => VideoEncodingQuality.Uhd2160p,
        Resolution.Original => throw new NotSupportedException(
            "Resolution.Original has no single target size when source images vary — " +
            "its exact policy is an M2 UI decision, not yet implemented."),
        _ => throw new ArgumentOutOfRangeException(nameof(resolution), resolution, null),
    };
}
