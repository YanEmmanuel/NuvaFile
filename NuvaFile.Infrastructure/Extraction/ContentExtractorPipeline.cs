using System.Diagnostics;
using System.Text;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Presentation;
using DocumentFormat.OpenXml.Spreadsheet;
using NuvaFile.Application.Abstractions;
using NuvaFile.Application.Models;

namespace NuvaFile.Infrastructure.Extraction;

public class ContentExtractorPipeline : IContentExtractor
{
    private static readonly HashSet<string> TextExtensions =
    [
        ".txt", ".md", ".csv", ".tsv", ".json", ".xml", ".yaml", ".yml", ".ini", ".log",
        ".cs", ".js", ".ts", ".py", ".java", ".go", ".rs", ".cpp", ".h", ".html", ".css",
        ".sql", ".sh"
    ];

    private static readonly HashSet<string> ImageExtensions =
    [
        ".png", ".jpg", ".jpeg", ".webp", ".tif", ".tiff", ".bmp"
    ];

    private static readonly HashSet<string> OfficeExtensions =
    [
        ".docx", ".xlsx", ".pptx"
    ];

    private readonly IndexerOptions _options;
    private readonly ProcessCommandRunner _commandRunner;
    private readonly bool _hasTesseract;
    private readonly bool _hasPdfToText;
    private readonly bool _hasPdfToPpm;

    public ContentExtractorPipeline(IndexerOptions options)
    {
        _options = options;
        _commandRunner = new ProcessCommandRunner();
        _hasTesseract = CommandExists("tesseract");
        _hasPdfToText = CommandExists("pdftotext");
        _hasPdfToPpm = CommandExists("pdftoppm");
    }

    public ExtractionDependenciesStatus GetDependenciesStatus()
    {
        return new ExtractionDependenciesStatus(_hasTesseract, _hasPdfToText, _hasPdfToPpm);
    }

    public async Task<ExtractionResult> ExtractAsync(string filePath, CancellationToken cancellationToken = default)
    {
        var extension = Path.GetExtension(filePath).ToLowerInvariant();

        if (TextExtensions.Contains(extension))
        {
            return await ExtractTextAsync(filePath, cancellationToken);
        }

        if (extension == ".pdf")
        {
            return await ExtractPdfAsync(filePath, cancellationToken);
        }

        if (ImageExtensions.Contains(extension))
        {
            return await ExtractImageAsync(filePath, cancellationToken);
        }

        if (OfficeExtensions.Contains(extension))
        {
            return await ExtractOfficeAsync(filePath, extension, cancellationToken);
        }

        return await ExtractUnknownAsync(filePath, cancellationToken);
    }

    private static async Task<ExtractionResult> ExtractTextAsync(string filePath, CancellationToken cancellationToken)
    {
        try
        {
            var content = await File.ReadAllTextAsync(filePath, cancellationToken);
            return ExtractionResult.Ok(content, "text");
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception)
        {
            return ExtractionResult.MetadataOnly("text_error", exception.Message);
        }
    }

    private async Task<ExtractionResult> ExtractPdfAsync(string filePath, CancellationToken cancellationToken)
    {
        if (!_hasPdfToText && !(_hasPdfToPpm && _hasTesseract))
        {
            return ExtractionResult.MetadataOnly("pdf_tools_unavailable");
        }

        if (!_hasPdfToText)
        {
            return await ExtractPdfWithOcrAsync(filePath, cancellationToken);
        }

        var pdftotext = await _commandRunner.RunAsync(
            "pdftotext",
            ["-q", filePath, "-"],
            _options.PdfTextTimeout,
            cancellationToken);

        if (pdftotext.TimedOut)
        {
            return ExtractionResult.Timeout("pdf_text_timeout");
        }

        if (pdftotext.Success)
        {
            var text = pdftotext.StandardOutput.Trim();
            if (text.Length >= 80)
            {
                return ExtractionResult.Ok(text, "pdf_text");
            }
        }

        return await ExtractPdfWithOcrAsync(filePath, cancellationToken);
    }

    private async Task<ExtractionResult> ExtractPdfWithOcrAsync(string filePath, CancellationToken cancellationToken)
    {
        if (!_hasPdfToPpm || !_hasTesseract)
        {
            return ExtractionResult.MetadataOnly("pdf_ocr_tools_unavailable");
        }

        var tempDirectory = Path.Combine(Path.GetTempPath(), "nuvafile", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDirectory);

        try
        {
            var outputPrefix = Path.Combine(tempDirectory, "page");
            var renderResult = await _commandRunner.RunAsync(
                "pdftoppm",
                ["-png", filePath, outputPrefix],
                _options.PdfOcrTimeout,
                cancellationToken);

            if (renderResult.TimedOut)
            {
                return ExtractionResult.Timeout("pdf_ocr_timeout");
            }

            if (!renderResult.Success)
            {
                return ExtractionResult.MetadataOnly("pdf_ocr_render_error", renderResult.StandardError);
            }

            var pageImages = Directory
                .EnumerateFiles(tempDirectory, "page-*.png", SearchOption.TopDirectoryOnly)
                .OrderBy(path => path, StringComparer.Ordinal)
                .ToList();

            if (pageImages.Count == 0)
            {
                return ExtractionResult.MetadataOnly("pdf_ocr_no_pages");
            }

            var builder = new StringBuilder();
            var startedAt = Stopwatch.StartNew();

            foreach (var imagePath in pageImages)
            {
                var remaining = _options.PdfOcrTimeout - startedAt.Elapsed;
                if (remaining <= TimeSpan.Zero)
                {
                    return ExtractionResult.Timeout("pdf_ocr_timeout");
                }

                var ocrResult = await _commandRunner.RunAsync(
                    "tesseract",
                    [imagePath, "stdout", "-l", _options.OcrLanguages],
                    remaining,
                    cancellationToken);

                if (ocrResult.TimedOut)
                {
                    return ExtractionResult.Timeout("pdf_ocr_timeout");
                }

                if (ocrResult.Success && !string.IsNullOrWhiteSpace(ocrResult.StandardOutput))
                {
                    builder.AppendLine(ocrResult.StandardOutput);
                }
            }

            var ocrText = builder.ToString().Trim();
            if (ocrText.Length == 0)
            {
                return ExtractionResult.MetadataOnly("pdf_ocr_empty");
            }

            return ExtractionResult.Ok(ocrText, "pdf_ocr");
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception)
        {
            return ExtractionResult.MetadataOnly("pdf_ocr_error", exception.Message);
        }
        finally
        {
            TryDeleteDirectory(tempDirectory);
        }
    }

    private async Task<ExtractionResult> ExtractImageAsync(string filePath, CancellationToken cancellationToken)
    {
        if (!_hasTesseract)
        {
            return ExtractionResult.MetadataOnly("image_ocr_tools_unavailable");
        }

        var ocrResult = await _commandRunner.RunAsync(
            "tesseract",
            [filePath, "stdout", "-l", _options.OcrLanguages],
            _options.ImageOcrTimeout,
            cancellationToken);

        if (ocrResult.TimedOut)
        {
            return ExtractionResult.Timeout("image_ocr_timeout");
        }

        if (!ocrResult.Success)
        {
            return ExtractionResult.MetadataOnly("image_ocr_error", ocrResult.StandardError);
        }

        return ExtractionResult.Ok(ocrResult.StandardOutput, "image_ocr");
    }

    private static Task<ExtractionResult> ExtractOfficeAsync(
        string filePath,
        string extension,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        try
        {
            return extension switch
            {
                ".docx" => Task.FromResult(ExtractionResult.Ok(ExtractDocx(filePath), "office_docx")),
                ".xlsx" => Task.FromResult(ExtractionResult.Ok(ExtractXlsx(filePath), "office_xlsx")),
                ".pptx" => Task.FromResult(ExtractionResult.Ok(ExtractPptx(filePath), "office_pptx")),
                _ => Task.FromResult(ExtractionResult.MetadataOnly("office_unsupported"))
            };
        }
        catch (Exception exception)
        {
            return Task.FromResult(ExtractionResult.MetadataOnly("office_error", exception.Message));
        }
    }

    private async Task<ExtractionResult> ExtractUnknownAsync(string filePath, CancellationToken cancellationToken)
    {
        try
        {
            var looksLikeText = await LooksLikeTextAsync(filePath, cancellationToken);
            if (!looksLikeText)
            {
                return ExtractionResult.MetadataOnly("metadata_only_binary_heuristic");
            }

            var content = await File.ReadAllTextAsync(filePath, cancellationToken);
            return ExtractionResult.Ok(content, "text_heuristic");
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception)
        {
            return ExtractionResult.MetadataOnly("metadata_only_unknown", exception.Message);
        }
    }

    private static string ExtractDocx(string filePath)
    {
        using var document = WordprocessingDocument.Open(filePath, false);
        return document.MainDocumentPart?.Document?.InnerText ?? string.Empty;
    }

    private static string ExtractXlsx(string filePath)
    {
        using var document = SpreadsheetDocument.Open(filePath, false);
        var workbookPart = document.WorkbookPart;

        if (workbookPart is null)
        {
            return string.Empty;
        }

        var sharedStrings = workbookPart.SharedStringTablePart?.SharedStringTable?
            .Elements<SharedStringItem>()
            .Select(item => item.InnerText)
            .ToList() ?? [];

        var builder = new StringBuilder();
        var sheets = workbookPart.Workbook.Sheets?.OfType<Sheet>() ?? Enumerable.Empty<Sheet>();

        foreach (var sheet in sheets)
        {
            var sheetId = sheet.Id?.Value;
            if (string.IsNullOrWhiteSpace(sheetId))
            {
                continue;
            }

            var worksheetPart = workbookPart.GetPartById(sheetId) as WorksheetPart;
            if (worksheetPart is null)
            {
                continue;
            }

            foreach (var cell in worksheetPart.Worksheet.Descendants<Cell>())
            {
                var cellValue = ReadCellValue(cell, sharedStrings);
                if (!string.IsNullOrWhiteSpace(cellValue))
                {
                    builder.Append(cellValue).Append(' ');
                }
            }
        }

        return builder.ToString();
    }

    private static string ReadCellValue(Cell cell, IReadOnlyList<string> sharedStrings)
    {
        if (cell.CellValue is null)
        {
            return cell.InnerText;
        }

        if (cell.DataType is null)
        {
            return cell.CellValue.InnerText;
        }

        if (cell.DataType.Value == CellValues.SharedString &&
            int.TryParse(cell.CellValue.InnerText, out var index) &&
            index >= 0 &&
            index < sharedStrings.Count)
        {
            return sharedStrings[index];
        }

        if (cell.DataType.Value == CellValues.InlineString)
        {
            return cell.InlineString?.InnerText ?? string.Empty;
        }

        return cell.CellValue.InnerText;
    }

    private static string ExtractPptx(string filePath)
    {
        using var document = PresentationDocument.Open(filePath, false);
        var presentationPart = document.PresentationPart;
        if (presentationPart is null)
        {
            return string.Empty;
        }

        var builder = new StringBuilder();

        foreach (var slidePart in presentationPart.SlideParts)
        {
            var texts = slidePart.Slide.Descendants<DocumentFormat.OpenXml.Drawing.Text>();
            foreach (var text in texts)
            {
                if (!string.IsNullOrWhiteSpace(text.Text))
                {
                    builder.Append(text.Text).Append(' ');
                }
            }
        }

        return builder.ToString();
    }

    private static async Task<bool> LooksLikeTextAsync(string filePath, CancellationToken cancellationToken)
    {
        var fileInfo = new FileInfo(filePath);
        var bytesToRead = (int)Math.Min(8192, fileInfo.Length);
        if (bytesToRead <= 0)
        {
            return true;
        }

        var buffer = new byte[bytesToRead];

        await using var stream = new FileStream(
            filePath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            8192,
            FileOptions.Asynchronous);

        var read = await stream.ReadAsync(buffer.AsMemory(0, bytesToRead), cancellationToken);

        for (var index = 0; index < read; index++)
        {
            if (buffer[index] == 0)
            {
                return false;
            }
        }

        return true;
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, true);
            }
        }
        catch
        {
        }
    }

    private static bool CommandExists(string command)
    {
        var pathEnvironment = Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrWhiteSpace(pathEnvironment))
        {
            return false;
        }

        var segments = pathEnvironment.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries);
        foreach (var segment in segments)
        {
            try
            {
                var candidate = Path.Combine(segment, command);
                if (File.Exists(candidate))
                {
                    return true;
                }

                if (OperatingSystem.IsWindows())
                {
                    var windowsCandidate = candidate + ".exe";
                    if (File.Exists(windowsCandidate))
                    {
                        return true;
                    }
                }
            }
            catch
            {
            }
        }

        return false;
    }
}
