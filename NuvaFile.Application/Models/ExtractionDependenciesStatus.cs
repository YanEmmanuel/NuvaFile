namespace NuvaFile.Application.Models;

public sealed record ExtractionDependenciesStatus(
    bool HasTesseract,
    bool HasPdfToText,
    bool HasPdfToPpm)
{
    public bool HasImageOcr => HasTesseract;
    public bool HasPdfText => HasPdfToText;
    public bool HasPdfOcr => HasTesseract && HasPdfToPpm;

    public string ToSummaryText()
    {
        return $"OCR: {(HasImageOcr ? "ok" : "indisponível")} | pdftotext: {(HasPdfText ? "ok" : "indisponível")} | pdftoppm: {(HasPdfToPpm ? "ok" : "indisponível")}";
    }
}
