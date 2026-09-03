using ClickToSlideshow.Core.Pptx;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using P = DocumentFormat.OpenXml.Presentation;

namespace ClickToSlideshow.Core.Tests;

public class PptxProjectReaderTests : IDisposable
{
    private readonly string _tempDirectory =
        Path.Combine(Path.GetTempPath(), "ClickToSlideshowTests", Guid.NewGuid().ToString());

    public PptxProjectReaderTests() => Directory.CreateDirectory(_tempDirectory);

    public void Dispose() => Directory.Delete(_tempDirectory, recursive: true);

    [Fact]
    public void ReadEmbeddedProject_PptxWithNoEmbeddedProjectData_ThrowsActionableMessage()
    {
        // A .pptx not saved by this app (or a stray customXml part from something else entirely,
        // e.g. PowerPoint's own SmartArt data) has no matching part for
        // PptxProjectXmlContract.RootElementName to find — this must fail clearly, not with a
        // NullReferenceException or a raw deserialization error.
        string path = Path.Combine(_tempDirectory, "no-project-data.pptx");
        using (PresentationDocument document = PresentationDocument.Create(path, PresentationDocumentType.Presentation))
        {
            PresentationPart presentationPart = document.AddPresentationPart();
            presentationPart.Presentation = new P.Presentation();
            presentationPart.Presentation.Save();
        }

        InvalidOperationException exception = Assert.Throws<InvalidOperationException>(
            () => PptxProjectReader.ReadEmbeddedProject(path));
        Assert.Contains("no embedded", exception.Message, StringComparison.OrdinalIgnoreCase);
    }
}
