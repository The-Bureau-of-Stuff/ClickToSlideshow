using ClickToSlideshow.Core.Model;

namespace ClickToSlideshow.Core.Playback;

/// <summary>
/// Decides which audio track should play next when one finishes during live playback (M3),
/// live-mirroring the export muxer's Loop/Trim semantics (spec §4.2) but triggered off
/// <c>MediaPlayer.MediaEnded</c> instead of precomputed — see
/// <see cref="Audio.MediaCompositionAudioMuxer"/>'s <c>AddLoopedToFillAsync</c>/
/// <c>AddSequentiallyAsync</c> for the export-side equivalent. A pure function, independently
/// testable without a live <c>MediaPlayer</c> — mirrors <see cref="Rendering.SlideTimeline"/>'s
/// role for the video side.
/// </summary>
public static class AudioSequencer
{
    /// <returns>The index of the track to play next, or <see langword="null"/> to stop and play
    /// silence for the remainder of the show.</returns>
    public static int? Advance(AudioMatch audioMatch, int trackCount, int endedTrackIndex, TimeSpan elapsed, TimeSpan runtime)
    {
        if (elapsed >= runtime)
        {
            return null;
        }

        int nextIndex = endedTrackIndex + 1;
        if (nextIndex < trackCount)
        {
            return nextIndex;
        }

        return audioMatch == AudioMatch.Loop ? 0 : null;
    }
}
