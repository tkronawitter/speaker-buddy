using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Presentation;
using A = DocumentFormat.OpenXml.Drawing;

namespace SpeakerBuddy.App.Tests;

/// <summary>Writes a minimal .pptx with one notes text per slide (null for a slide without notes).</summary>
internal static class TestDeckFile
{
    public static void Write(string path, params string?[] notes)
    {
        using var document = PresentationDocument.Create(path, PresentationDocumentType.Presentation);
        var presentationPart = document.AddPresentationPart();
        var slideIds = new SlideIdList();
        presentationPart.Presentation = new Presentation(slideIds);
        uint id = 256;
        foreach (var text in notes)
        {
            var slide = presentationPart.AddNewPart<SlidePart>();
            slide.Slide = new Slide(new CommonSlideData(new ShapeTree()));
            if (text is not null)
            {
                slide.AddNewPart<NotesSlidePart>().NotesSlide = new NotesSlide(new CommonSlideData(new ShapeTree(
                    new Shape(
                        new NonVisualShapeProperties(
                            new NonVisualDrawingProperties { Id = 2, Name = "Notes" },
                            new NonVisualShapeDrawingProperties(),
                            new ApplicationNonVisualDrawingProperties(new PlaceholderShape { Type = PlaceholderValues.Body })),
                        new ShapeProperties(),
                        new TextBody(new OpenXmlElement[] { new A.BodyProperties(), new A.ListStyle(), new A.Paragraph(new A.Run(new A.Text(text))) })))));
            }

            slideIds.Append(new SlideId { Id = id++, RelationshipId = presentationPart.GetIdOfPart(slide) });
        }
    }
}
