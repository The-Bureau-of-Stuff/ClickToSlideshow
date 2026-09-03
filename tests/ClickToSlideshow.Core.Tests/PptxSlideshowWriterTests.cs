using ClickToSlideshow.Core.Model;
using ClickToSlideshow.Core.Pptx;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Validation;
using P = DocumentFormat.OpenXml.Presentation;
using Windows.Graphics.Imaging;
using Windows.Storage;
using Windows.Storage.Streams;

namespace ClickToSlideshow.Core.Tests;

public class PptxSlideshowWriterTests : IDisposable
{
    private readonly string _tempDirectory =
        Path.Combine(Path.GetTempPath(), "ClickToSlideshowTests", Guid.NewGuid().ToString());

    public PptxSlideshowWriterTests() => Directory.CreateDirectory(_tempDirectory);

    public void Dispose() => Directory.Delete(_tempDirectory, recursive: true);

    private string PptxPath => Path.Combine(_tempDirectory, "show.pptx");

    [Fact]
    public async Task WriteAsync_TwoSlidesWithAudio_ProducesSchemaValidPackage()
    {
        SlideshowProject project = await BuildProjectAsync(withAudio: true);

        await PptxSlideshowWriter.WriteAsync(project, PptxPath);

        using PresentationDocument document = PresentationDocument.Open(PptxPath, isEditable: false);
        var validator = new OpenXmlValidator();
        List<ValidationErrorInfo> errors = [.. validator.Validate(document)];

        Assert.True(errors.Count == 0, string.Join("\n", errors.Select(e => $"{e.Path?.XPath}: {e.Description}")));
    }

    [Fact]
    public async Task WriteAsync_TwoSlideProject_WritesTwoSlideParts()
    {
        SlideshowProject project = await BuildProjectAsync(withAudio: false);

        await PptxSlideshowWriter.WriteAsync(project, PptxPath);

        using PresentationDocument document = PresentationDocument.Open(PptxPath, isEditable: false);
        Assert.Equal(2, document.PresentationPart!.SlideParts.Count());
    }

    [Fact]
    public async Task WriteAsync_SlideLayoutPart_HasBackReferenceToItsSlideMaster()
    {
        // OpenXmlValidator (and the master->layout relationship the SlideLayoutIdList needs)
        // stays silent if this is missing, but real PowerPoint refuses to open the file cleanly
        // without it ("PowerPoint found a problem with content ... can attempt to repair") —
        // confirmed by opening a version of this writer's output that omitted it.
        SlideshowProject project = await BuildProjectAsync(withAudio: false);

        await PptxSlideshowWriter.WriteAsync(project, PptxPath);

        using PresentationDocument document = PresentationDocument.Open(PptxPath, isEditable: false);
        SlidePart slidePart = document.PresentationPart!.SlideParts.First();
        SlideLayoutPart layoutPart = slidePart.SlideLayoutPart!;

        Assert.Contains(layoutPart.Parts, pair => pair.OpenXmlPart is SlideMasterPart);
    }

    [Fact]
    public async Task WriteAsync_ThenReadEmbeddedProject_RoundTripsProjectSettings()
    {
        SlideshowProject project = await BuildProjectAsync(withAudio: true);

        await PptxSlideshowWriter.WriteAsync(project, PptxPath);
        SlideshowProject reloaded = PptxProjectReader.ReadEmbeddedProject(PptxPath);

        Assert.Equal(project.Slides.Count, reloaded.Slides.Count);
        Assert.Equal(project.Slides[0].SourcePath, reloaded.Slides[0].SourcePath);
        Assert.Equal(project.Slides[0].DurationMs, reloaded.Slides[0].DurationMs);
        Assert.Equal(project.Slides[1].RotationDegrees, reloaded.Slides[1].RotationDegrees);
        Assert.Equal(project.TransitionKind, reloaded.TransitionKind);
        Assert.Equal(project.TransitionMs, reloaded.TransitionMs);
        Assert.Equal(project.Resolution, reloaded.Resolution);
        Assert.Equal(project.FitMode, reloaded.FitMode);
        Assert.Equal(project.AudioMatch, reloaded.AudioMatch);
        Assert.Single(reloaded.AudioTracks);
        Assert.Equal(project.AudioTracks[0].SourcePath, reloaded.AudioTracks[0].SourcePath);
    }

    [Fact]
    public async Task WriteAsync_WithFitSlidesAudioMatch_EmbedsOriginalUnscaledDurationsNotRenderedOnes()
    {
        // FitSlides is the one AudioMatch mode that makes WriteAsync's internal rendering view
        // (SlideshowRenderer.EffectiveProject) differ from the project it's handed — this
        // project's slides sum to 7000ms + 1 transition (500ms) = 7500ms against a 4000ms audio
        // track, so EffectiveProject scales every slide duration by 4000/7500 for rendering.
        // The embedded custom XML part must still carry the original, unscaled 3000/4000ms
        // values (spec §4.2: FitSlides "never rewrites the stored per-slide values"), exactly
        // like SlideshowProjectFile.Save already guarantees for plain JSON.
        SlideshowProject project = await BuildProjectAsync(withAudio: true);
        project.AudioMatch = AudioMatch.FitSlides;
        project.AudioTracks[0] = new AudioTrack { SourcePath = project.AudioTracks[0].SourcePath, DurationMs = 4000 };

        await PptxSlideshowWriter.WriteAsync(project, PptxPath);
        SlideshowProject reloaded = PptxProjectReader.ReadEmbeddedProject(PptxPath);

        Assert.Equal(3000, reloaded.Slides[0].DurationMs);
        Assert.Equal(4000, reloaded.Slides[1].DurationMs);
    }

    [Fact]
    public async Task WriteAsync_SlideNotes_ContainOriginalFileName()
    {
        SlideshowProject project = await BuildProjectAsync(withAudio: false);

        await PptxSlideshowWriter.WriteAsync(project, PptxPath);

        using PresentationDocument document = PresentationDocument.Open(PptxPath, isEditable: false);
        SlidePart firstSlide = document.PresentationPart!.SlideParts.First();
        string notesText = firstSlide.NotesSlidePart!.NotesSlide!.InnerText;

        Assert.Contains(Path.GetFileName(project.Slides[0].SourcePath), notesText);
    }

    [Fact]
    public async Task WriteAsync_RotatedSlide_SetsRotationOnPictureShapeTransform()
    {
        SlideshowProject project = await BuildProjectAsync(withAudio: false);

        await PptxSlideshowWriter.WriteAsync(project, PptxPath);

        using PresentationDocument document = PresentationDocument.Open(PptxPath, isEditable: false);
        SlidePart rotatedSlidePart = document.PresentationPart!.SlideParts.ElementAt(1);
        P.Picture picture = rotatedSlidePart.Slide!.CommonSlideData!.ShapeTree!.Elements<P.Picture>().Single();

        // Slide 1 (index 1) was built with RotationDegrees = 90 below.
        Assert.Equal(90 * 60000, picture.ShapeProperties!.Transform2D!.Rotation!.Value);
    }

    private async Task<SlideshowProject> BuildProjectAsync(bool withAudio)
    {
        string firstImagePath = await WriteTestJpegAsync("first.jpg", 200, 100);
        string secondImagePath = await WriteTestJpegAsync("second.jpg", 100, 200);

        var project = new SlideshowProject
        {
            Slides =
            {
                new Slide { SourcePath = firstImagePath, DurationMs = 3000 },
                new Slide { SourcePath = secondImagePath, DurationMs = 4000, RotationDegrees = 90, TransitionIn = TransitionKind.PushLeft },
            },
            TransitionKind = TransitionKind.Crossfade,
            TransitionMs = 500,
            Resolution = Resolution.HD1080p,
            FitMode = FitMode.Fit,
            AudioMatch = AudioMatch.Trim,
        };

        if (withAudio)
        {
            string audioPath = await WriteTestWavAsync("track.wav");
            project.AudioTracks.Add(new AudioTrack { SourcePath = audioPath, DurationMs = 5000 });
        }

        return project;
    }

    private async Task<string> WriteTestJpegAsync(string fileName, int width, int height)
    {
        string path = Path.Combine(_tempDirectory, fileName);
        using SoftwareBitmap sourceBitmap = new(BitmapPixelFormat.Bgra8, width, height, BitmapAlphaMode.Premultiplied);

        StorageFolder folder = await StorageFolder.GetFolderFromPathAsync(_tempDirectory);
        StorageFile outputFile = await folder.CreateFileAsync(fileName, CreationCollisionOption.ReplaceExisting);

        using IRandomAccessStream stream = await outputFile.OpenAsync(FileAccessMode.ReadWrite);
        BitmapEncoder encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.JpegEncoderId, stream);
        encoder.SetSoftwareBitmap(sourceBitmap);
        await encoder.FlushAsync();

        return path;
    }

    // A minimal-but-real WAV file: MediaDataPart.FeedData just copies bytes into the package, so
    // this never needs to actually decode — only File.OpenRead needs to succeed.
    private async Task<string> WriteTestWavAsync(string fileName)
    {
        string path = Path.Combine(_tempDirectory, fileName);
        byte[] silentPcmWav =
        [
            0x52, 0x49, 0x46, 0x46, 0x24, 0x00, 0x00, 0x00, 0x57, 0x41, 0x56, 0x45, 0x66, 0x6D, 0x74, 0x20,
            0x10, 0x00, 0x00, 0x00, 0x01, 0x00, 0x01, 0x00, 0x44, 0xAC, 0x00, 0x00, 0x88, 0x58, 0x01, 0x00,
            0x02, 0x00, 0x10, 0x00, 0x64, 0x61, 0x74, 0x61, 0x00, 0x00, 0x00, 0x00,
        ];
        await File.WriteAllBytesAsync(path, silentPcmWav);
        return path;
    }
}
