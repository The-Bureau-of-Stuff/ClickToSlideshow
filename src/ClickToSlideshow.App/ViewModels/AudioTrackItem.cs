using ClickToSlideshow.Core.Model;

namespace ClickToSlideshow.App.ViewModels;

// One row in the audio strip. AudioTrack itself is immutable (SourcePath/DurationMs are both
// init-only) so, unlike SlideItem, there is nothing here that changes after construction —
// this is a plain display wrapper, not an ObservableObject.
public sealed class AudioTrackItem
{
    public AudioTrackItem(AudioTrack track)
    {
        Track = track;
        FileName = Path.GetFileName(track.SourcePath);
    }

    public Guid Id { get; } = Guid.NewGuid();

    public AudioTrack Track { get; }

    public string SourcePath => Track.SourcePath;

    public string FileName { get; }

    public int DurationMs => Track.DurationMs;

    public string FormattedDuration => MainViewModel.FormatDuration(DurationMs);
}
