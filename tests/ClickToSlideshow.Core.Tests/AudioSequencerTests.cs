using ClickToSlideshow.Core.Model;
using ClickToSlideshow.Core.Playback;

namespace ClickToSlideshow.Core.Tests;

public class AudioSequencerTests
{
    [Fact]
    public void Advance_MidPlaylist_ReturnsNextTrackInOrder()
    {
        int? next = AudioSequencer.Advance(
            AudioMatch.Loop, trackCount: 3, endedTrackIndex: 0,
            elapsed: TimeSpan.FromSeconds(1), runtime: TimeSpan.FromSeconds(10));

        Assert.Equal(1, next);
    }

    [Fact]
    public void Advance_LoopPastLastTrackBeforeRuntimeEnds_WrapsToFirstTrack()
    {
        int? next = AudioSequencer.Advance(
            AudioMatch.Loop, trackCount: 3, endedTrackIndex: 2,
            elapsed: TimeSpan.FromSeconds(4.5), runtime: TimeSpan.FromSeconds(10));

        Assert.Equal(0, next);
    }

    [Fact]
    public void Advance_LoopOnceRuntimeReached_StopsInsteadOfWrapping()
    {
        int? next = AudioSequencer.Advance(
            AudioMatch.Loop, trackCount: 3, endedTrackIndex: 2,
            elapsed: TimeSpan.FromSeconds(10), runtime: TimeSpan.FromSeconds(10));

        Assert.Null(next);
    }

    [Fact]
    public void Advance_TrimPastLastTrack_StopsRegardlessOfRemainingRuntime()
    {
        int? next = AudioSequencer.Advance(
            AudioMatch.Trim, trackCount: 3, endedTrackIndex: 2,
            elapsed: TimeSpan.FromSeconds(4.5), runtime: TimeSpan.FromSeconds(10));

        Assert.Null(next);
    }

    [Fact]
    public void Advance_FitSlidesPastLastTrack_StopsLikeTrim()
    {
        int? next = AudioSequencer.Advance(
            AudioMatch.FitSlides, trackCount: 2, endedTrackIndex: 1,
            elapsed: TimeSpan.FromSeconds(1), runtime: TimeSpan.FromSeconds(10));

        Assert.Null(next);
    }

    [Fact]
    public void Advance_SingleTrackLoop_RestartsSameTrack()
    {
        int? next = AudioSequencer.Advance(
            AudioMatch.Loop, trackCount: 1, endedTrackIndex: 0,
            elapsed: TimeSpan.FromSeconds(1), runtime: TimeSpan.FromSeconds(10));

        Assert.Equal(0, next);
    }
}
