# NuvaFile

NuvaFile is a local-first semantic file search application for desktop environments based on GTK4 and Libadwaita.

It indexes files and folders into a SQLite search database, extracts text from supported documents, generates embeddings, and lets you search your local archive using natural language queries.

## Features

- Local semantic and hybrid search over files and folders
- GTK4 + Libadwaita desktop UI
- Incremental indexing with file system watching
- SQLite-backed search index
- OCR support for images and scanned PDFs
- Office document text extraction for `.docx`, `.xlsx`, and `.pptx`
- Ollama embedding support with local fallback embeddings
- Natural language query cleanup for simple requests such as `I want paçoca`
- Result selection that reveals the file location in the system file manager

## Tech Stack

- .NET 10
- GTK4 / Libadwaita via `GirCore`
- Entity Framework Core + SQLite
- Open XML SDK
- Optional Ollama embeddings
- Optional Tesseract OCR + Poppler tools

## Project Structure

- `NuvaFile.Domain`: entities, contracts, and shared domain models
- `NuvaFile.Application`: indexing, chunking, search, and application logic
- `NuvaFile.Infrastructure`: persistence, OCR/document extraction, embedding providers
- `NuvaFile.UI`: Libadwaita desktop application
- `NuvaFile.Application.Tests`: unit tests for the search layer

## Requirements

Minimum:

- .NET 10 SDK
- A Linux desktop with GTK4 and Libadwaita runtime libraries

Recommended for full extraction support:

- `tesseract`
- `pdftotext`
- `pdftoppm`
- Ollama running locally if you want model-based embeddings

Example packages on Ubuntu:

```bash
sudo apt install libgtk-4-1 libadwaita-1-0 tesseract-ocr poppler-utils
```

## Configuration

NuvaFile uses sane defaults, but you can override the embedding provider through environment variables:

- `NUVAFILE_EMBEDDING_PROVIDER`: `ollama` or `local`
- `NUVAFILE_OLLAMA_ENDPOINT`: defaults to `http://127.0.0.1:11434`
- `NUVAFILE_OLLAMA_MODEL`: defaults to `bge-m3`
- `NUVAFILE_DISABLE_WATCHER`: set to `1` to disable file watching
- `NUVAFILE_SKIP_STARTUP_INDEX`: set to `1` to skip automatic indexing on startup

## Running

Build the solution:

```bash
dotnet build NuvaFile.sln
```

Run the desktop UI:

```bash
dotnet run --project ./NuvaFile.UI
```

Run tests:

```bash
dotnet test NuvaFile.sln
```

## Search Behavior

NuvaFile combines:

- lexical matching
- semantic similarity
- file name and path boosts
- simple intent cleanup from natural language queries

That means a query like `I want paçoca` or `quero paçoca` is reduced to the meaningful concept and matched against indexed content, file names, and paths.

## Extraction Support

Current extraction pipeline includes:

- plain text and code files
- PDFs via `pdftotext`
- PDF OCR fallback via `pdftoppm` + `tesseract`
- image OCR via `tesseract`
- Office files via Open XML

If a tool is unavailable, NuvaFile falls back to metadata-only indexing where possible.

## License

This project is licensed under the MIT License.

See [LICENSE](./LICENSE).
