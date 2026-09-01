using ClickToSlideshow.Core.Audio;
using ClickToSlideshow.Core.Model;
using ClickToSlideshow.Core.Video;

namespace ClickToSlideshow.Core;

/// <summary>
/// Top-level orchestrator: renders a <see cref="SlideshowProject"/> to a finished MP4. Skips
/// the audio-mux pass entirely when there are no audio tracks, rather than paying its re-encode
/// cost for nothing.
/// </summary>
public static class SlideshowRenderer
{
    public static async Task RenderAsync(
        SlideshowProject project,
        string outputPath,
        IAudioMuxer? audioMuxer = null,
        CancellationToken cancellationToken = default)
    {
        SlideshowProject effective = project.AudioMatch == AudioMatch.FitSlides && project.AudioTracks.Count > 0
            ? WithSlideDurationsFitToAudio(project)
            : project;

        if (effective.AudioTracks.Count == 0)
        {
            await Mp4VideoRenderer.RenderVideoOnlyAsync(effective, outputPath, cancellationToken);
            return;
        }

        string videoOnlyPath = Path.Combine(Path.GetTempPath(), "ClickToSlideshow", $"{Guid.NewGuid()}.mp4");
        try
        {
            await Mp4VideoRenderer.RenderVideoOnlyAsync(effective, videoOnlyPath, cancellationToken);

            IAudioMuxer muxer = audioMuxer ?? new MediaCompositionAudioMuxer();
            await muxer.MuxAsync(videoOnlyPath, effective, outputPath, cancellationToken);
        }
        finally
        {
            File.Delete(videoOnlyPath);
        }
    }

    /// <summary>
    /// FitSlides scales every slide duration proportionally so the show matches the audio, and
    /// never rewrites the caller's stored values (spec §4.2) — returns a new project rather than
    /// mutating <paramref name="project"/>.
    /// </summary>
    private static SlideshowProject WithSlideDurationsFitToAudio(SlideshowProject project)
    {
        long totalAudioMs = project.AudioTracks.Sum(track => (long)track.DurationMs);
        long currentSlideMs = project.Slides.Sum(slide => (long)(slide.DurationMs ?? project.DefaultSlideMs));
        long transitionMs = (long)(project.Slides.Count - 1) * project.TransitionMs;
        long targetSlideMs = totalAudioMs - transitionMs;

        if (currentSlideMs <= 0 || targetSlideMs <= 0)
        {
            return project;
        }

        double scale = (double)targetSlideMs / currentSlideMs;

        List<Slide> scaledSlides = project.Slides.Select(slide => new Slide
        {
            SourcePath = slide.SourcePath,
            DurationMs = (int)Math.Round((slide.DurationMs ?? project.DefaultSlideMs) * scale),
            RotationDegrees = slide.RotationDegrees,
            TransitionIn = slide.TransitionIn,
        }).ToList();

        return new SlideshowProject
        {
            FormatVersion = project.FormatVersion,
            Slides = scaledSlides,
            AudioTracks = project.AudioTracks,
            DefaultSlideMs = (int)Math.Round(project.DefaultSlideMs * scale),
            TransitionKind = project.TransitionKind,
            TransitionMs = project.TransitionMs,
            Resolution = project.Resolution,
            FitMode = project.FitMode,
            BackgroundColor = project.BackgroundColor,
            AudioMatch = project.AudioMatch,
        };
    }
}
