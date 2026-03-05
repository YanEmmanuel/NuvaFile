using System.Collections.Concurrent;
using System.Diagnostics;
using Adw;
using Gtk;
using Microsoft.Extensions.DependencyInjection;
using NuvaFile.Application.Abstractions;
using NuvaFile.Application.Models;
using NuvaFile.Application.Services;
using NuvaFile.Domain.Entities;
using NuvaFile.Domain.Interfaces;
using NuvaFile.Infrastructure.AI;
using NuvaFile.Infrastructure.Persistence;

namespace NuvaFile.UI;

public sealed class MainWindow
{
    private readonly Adw.ApplicationWindow _window;
    private readonly IServiceProvider _serviceProvider;
    private readonly IndexerOptions _options;
    private readonly SemaphoreSlim _indexingGate = new(1, 1);
    private readonly CancellationTokenSource _shutdown = new();
    private readonly ConcurrentQueue<string> _activityQueue = new();
    private readonly object _activityLock = new();
    private readonly Queue<string> _activityLines = new();
    private readonly Dictionary<ListBoxRow, SearchResultRow> _rowsByWidget = new();

    private ViewStack _viewStack = null!;
    private ToastOverlay _toastOverlay = null!;
    private EntryRow _queryEntry = null!;
    private Button _searchButton = null!;
    private Button _updateButton = null!;
    private Button _reindexButton = null!;
    private Button _openButton = null!;
    private Button _openFolderButton = null!;
    private EntryRow _kindFilterEntry = null!;
    private EntryRow _extensionFilterEntry = null!;
    private EntryRow _pathFilterEntry = null!;
    private EntryRow _modifiedFromFilterEntry = null!;
    private EntryRow _modifiedToFilterEntry = null!;
    private EntryRow _sizeMinFilterEntry = null!;
    private EntryRow _sizeMaxFilterEntry = null!;
    private EntryRow _scoreMinFilterEntry = null!;
    private EntryRow _searchModeFilterEntry = null!;
    private EntryRow _sourceFilterEntry = null!;
    private EntryRow _sortFilterEntry = null!;

    private ActionRow _resultsSummaryRow = null!;
    private ActionRow _statusRow = null!;
    private ActionRow _statsRow = null!;
    private ActionRow _modelRow = null!;
    private ActionRow _dependencyRow = null!;
    private ActionRow _rootRow = null!;
    private ActionRow _databaseRow = null!;
    private ActionRow _currentFileRow = null!;
    private ActionRow _etaRow = null!;
    private ActionRow _detailSelectionRow = null!;
    private ActionRow _detailPathRow = null!;
    private ActionRow _detailMetricsRow = null!;

    private ProgressBar _indexingProgressBar = null!;
    private ListBox _resultsList = null!;
    private Gtk.Stack _resultsContentStack = null!;
    private StatusPage _resultsStatusPage = null!;
    private TextBuffer _activityBuffer = null!;
    private TextBuffer _detailBuffer = null!;

    private FileSystemWatcher? _watcher;
    private System.Threading.Timer? _watchDebounceTimer;
    private int _pendingWatchChanges;
    private bool _isIndexing;
    private DateTime _lastProgressUiUpdateUtc = DateTime.MinValue;
    private int _lastProgressLoggedProcessed;
    private DateTime _indexingStartedUtc = DateTime.MinValue;

    private SearchResultRow? _selectedResult;
    private string _statusText = "Inicializando a aplicação";
    private string _statsText = "Itens: 0 | Arquivos: 0 | Pastas: 0 | Chunks: 0";
    private string _modelText = "Detectando pipeline de embeddings";
    private string _dependencyText = "Detectando dependências OCR/PDF";
    private readonly string _rootText;
    private readonly string _databaseText;
    private string _currentFileText = "Nenhum arquivo em processamento";
    private string _etaText = "Nenhuma indexação em andamento";
    private string _activityText = string.Empty;
    private string _detailText = "Selecione um resultado na página Buscar para inspecionar o trecho.";
    private string _resultsSummaryText = "Digite uma consulta para procurar no índice local.";

    public MainWindow(Gtk.Application application, IServiceProvider serviceProvider, IndexerOptions options)
    {
        _serviceProvider = serviceProvider;
        _options = options;
        _rootText = _options.RootPath;
        _databaseText = DatabasePathResolver.GetDatabasePath();

        _window = Adw.ApplicationWindow.New(application);
        _window.SetTitle("NuvaFile");
        _window.SetDefaultSize(1180, 860);
        _window.SetSizeRequest(960, 640);

        BuildUi();
        BindEvents();
        InitializeRows();

        _ = InitializeAsync();
    }

    public void Present()
    {
        _window.Present();
    }

    private void BuildUi()
    {
        _viewStack = ViewStack.New();
        _viewStack.SetHhomogeneous(false);
        _viewStack.SetVhomogeneous(false);
        _viewStack.SetEnableTransitions(true);

        _viewStack.AddTitledWithIcon(BuildSearchPage(), "search", "Buscar", "system-search-symbolic");
        _viewStack.AddTitledWithIcon(BuildSystemPage(), "system", "Sistema", "utilities-system-monitor-symbolic");
        _viewStack.AddTitledWithIcon(BuildInspectorPage(), "inspector", "Inspector", "document-properties-symbolic");

        var titleWidget = ViewSwitcherTitle.New();
        titleWidget.SetTitle("NuvaFile");
        titleWidget.SetSubtitle("Libadwaita puro, dividido em páginas");
        titleWidget.SetStack(_viewStack);
        titleWidget.SetViewSwitcherEnabled(true);

        var headerBar = Adw.HeaderBar.New();
        headerBar.SetShowBackButton(false);
        headerBar.SetTitleWidget(titleWidget);

        _toastOverlay = ToastOverlay.New();
        _toastOverlay.SetChild(_viewStack);

        var toolbarView = ToolbarView.New();
        toolbarView.AddTopBar(headerBar);
        toolbarView.SetContent(_toastOverlay);

        _window.SetContent(toolbarView);
    }

    private Widget BuildSearchPage()
    {
        var page = PreferencesPage.New();
        page.SetTitle("Buscar");
        page.SetDescription("Consulta híbrida, filtros técnicos e lista de resultados.");
        page.SetIconName("system-search-symbolic");

        var queryGroup = PreferencesGroup.New();
        queryGroup.SetTitle("Consulta");
        queryGroup.SetDescription("Use uma frase natural e refine com filtros só quando precisar.");

        _queryEntry = EntryRow.New();
        _queryEntry.SetTitle("Pesquisar no acervo local");
        _queryEntry.SetShowApplyButton(true);
        queryGroup.Add(_queryEntry);

        var searchActionRow = ActionRow.New();
        searchActionRow.SetTitle("Ações da busca");
        searchActionRow.SetSubtitle("Executa busca, atualização incremental e reindexação completa.");
        searchActionRow.SetSubtitleLines(2);

        _searchButton = Button.NewWithLabel("Buscar");
        _searchButton.AddCssClass("suggested-action");

        _updateButton = Button.NewWithLabel("Atualizar");
        _reindexButton = Button.NewWithLabel("Reindexar");

        searchActionRow.AddSuffix(BuildButtonStrip(_searchButton, _updateButton, _reindexButton));
        queryGroup.Add(searchActionRow);

        var filtersRow = ExpanderRow.New();
        filtersRow.SetTitle("Filtros avançados");
        filtersRow.SetSubtitle("Tipo, extensão, datas, score mínimo, origem e modo de busca.");
        filtersRow.SetSubtitleLines(2);
        filtersRow.SetExpanded(false);

        _kindFilterEntry = CreateEntryRow("Tipo", "all");
        _extensionFilterEntry = CreateEntryRow("Extensão");
        _pathFilterEntry = CreateEntryRow("Caminho contém");
        _modifiedFromFilterEntry = CreateEntryRow("Modificado de (UTC)");
        _modifiedToFilterEntry = CreateEntryRow("Modificado até (UTC)");
        _sizeMinFilterEntry = CreateEntryRow("Tamanho mínimo em bytes");
        _sizeMaxFilterEntry = CreateEntryRow("Tamanho máximo em bytes");
        _scoreMinFilterEntry = CreateEntryRow(
            "Score mínimo (0-1)",
            _options.MinScore.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture));
        _searchModeFilterEntry = CreateEntryRow("Modo: hybrid | lexical | semantic", "hybrid");
        _sourceFilterEntry = CreateEntryRow("Origem: ocr | text | pdf | office | metadata");
        _sortFilterEntry = CreateEntryRow("Ordenação: relevance | date", "relevance");

        filtersRow.AddRow(_kindFilterEntry);
        filtersRow.AddRow(_extensionFilterEntry);
        filtersRow.AddRow(_pathFilterEntry);
        filtersRow.AddRow(_modifiedFromFilterEntry);
        filtersRow.AddRow(_modifiedToFilterEntry);
        filtersRow.AddRow(_sizeMinFilterEntry);
        filtersRow.AddRow(_sizeMaxFilterEntry);
        filtersRow.AddRow(_scoreMinFilterEntry);
        filtersRow.AddRow(_searchModeFilterEntry);
        filtersRow.AddRow(_sourceFilterEntry);
        filtersRow.AddRow(_sortFilterEntry);
        queryGroup.Add(filtersRow);

        var resultsGroup = PreferencesGroup.New();
        resultsGroup.SetTitle("Resultados");
        resultsGroup.SetDescription("Selecione uma linha para preencher a página Inspector.");

        _resultsSummaryRow = CreateInfoRow("Estado da busca", _resultsSummaryText, "edit-find-symbolic");
        resultsGroup.Add(_resultsSummaryRow);

        _resultsList = ListBox.New();
        _resultsList.SetSelectionMode(SelectionMode.Single);
        _resultsList.AddCssClass("boxed-list");
        _resultsList.AddCssClass("navigation-sidebar");

        var resultsScroller = ScrolledWindow.New();
        resultsScroller.SetPolicy(PolicyType.Never, PolicyType.Automatic);
        resultsScroller.SetMinContentHeight(420);
        resultsScroller.SetVexpand(true);
        resultsScroller.SetChild(_resultsList);

        _resultsStatusPage = StatusPage.New();
        _resultsStatusPage.SetIconName("system-search-symbolic");
        _resultsStatusPage.SetTitle("Nenhuma busca executada");
        _resultsStatusPage.SetDescription(_resultsSummaryText);

        _resultsContentStack = Gtk.Stack.New();
        _resultsContentStack.SetVexpand(true);
        _resultsContentStack.AddNamed(_resultsStatusPage, "empty");
        _resultsContentStack.AddNamed(resultsScroller, "results");
        _resultsContentStack.SetVisibleChildName("empty");
        resultsGroup.Add(_resultsContentStack);

        page.Add(queryGroup);
        page.Add(resultsGroup);
        return WrapPage(page);
    }

    private Widget BuildSystemPage()
    {
        var page = PreferencesPage.New();
        page.SetTitle("Sistema");
        page.SetDescription("Status do índice, dependências e log de atividade.");
        page.SetIconName("utilities-system-monitor-symbolic");

        var stateGroup = PreferencesGroup.New();
        stateGroup.SetTitle("Estado atual");

        _statusRow = CreateInfoRow("Status", _statusText, "media-playback-start-symbolic");
        _statsRow = CreateInfoRow("Coleção", _statsText, "folder-saved-search-symbolic");
        _currentFileRow = CreateInfoRow("Arquivo atual", _currentFileText, "document-open-recent-symbolic");
        _etaRow = CreateInfoRow("Tempo restante", _etaText, "alarm-symbolic");

        stateGroup.Add(_statusRow);
        stateGroup.Add(_statsRow);
        stateGroup.Add(_currentFileRow);
        stateGroup.Add(_etaRow);

        var infraGroup = PreferencesGroup.New();
        infraGroup.SetTitle("Infraestrutura");

        _modelRow = CreateInfoRow("Modelo", _modelText, "applications-science-symbolic");
        _dependencyRow = CreateInfoRow("Dependências OCR/PDF", _dependencyText, "package-x-generic-symbolic");
        _rootRow = CreateInfoRow("Raiz indexada", _rootText, "folder-symbolic");
        _databaseRow = CreateInfoRow("Banco local", _databaseText, "drive-harddisk-symbolic");

        infraGroup.Add(_modelRow);
        infraGroup.Add(_dependencyRow);
        infraGroup.Add(_rootRow);
        infraGroup.Add(_databaseRow);

        var progressGroup = PreferencesGroup.New();
        progressGroup.SetTitle("Indexação");
        progressGroup.SetDescription("Barra de progresso e log recente do watcher/indexador.");

        _indexingProgressBar = ProgressBar.New();
        _indexingProgressBar.SetShowText(false);
        _indexingProgressBar.SetFraction(0);

        var progressBox = Box.New(Orientation.Vertical, 12);
        progressBox.Append(_indexingProgressBar);
        progressGroup.Add(progressBox);

        var activityView = TextView.New();
        activityView.SetEditable(false);
        activityView.SetCursorVisible(false);
        activityView.SetMonospace(true);
        activityView.SetWrapMode(WrapMode.WordChar);
        activityView.SetVexpand(true);
        _activityBuffer = activityView.GetBuffer();

        var activityScroller = ScrolledWindow.New();
        activityScroller.SetPolicy(PolicyType.Never, PolicyType.Automatic);
        activityScroller.SetMinContentHeight(360);
        activityScroller.SetVexpand(true);
        activityScroller.SetChild(activityView);
        progressGroup.Add(activityScroller);

        page.Add(stateGroup);
        page.Add(infraGroup);
        page.Add(progressGroup);
        return WrapPage(page);
    }

    private Widget BuildInspectorPage()
    {
        var page = PreferencesPage.New();
        page.SetTitle("Inspector");
        page.SetDescription("Metadados e trecho do resultado selecionado.");
        page.SetIconName("document-properties-symbolic");

        var selectionGroup = PreferencesGroup.New();
        selectionGroup.SetTitle("Seleção atual");

        _detailSelectionRow = CreateInfoRow("Item", "Nenhum resultado selecionado.", "text-x-generic-symbolic");
        _detailPathRow = CreateInfoRow("Caminho", "-", "folder-symbolic");
        _detailMetricsRow = CreateInfoRow("Métricas", "-", "starred-symbolic");

        selectionGroup.Add(_detailSelectionRow);
        selectionGroup.Add(_detailPathRow);
        selectionGroup.Add(_detailMetricsRow);

        var openActionsRow = ActionRow.New();
        openActionsRow.SetTitle("Abrir resultado");
        openActionsRow.SetSubtitle("Abra o arquivo diretamente ou revele a pasta no gerenciador.");
        openActionsRow.SetSubtitleLines(2);

        _openButton = Button.NewWithLabel("Abrir");
        _openButton.SetSensitive(false);
        _openFolderButton = Button.NewWithLabel("Abrir pasta");
        _openFolderButton.SetSensitive(false);

        openActionsRow.AddSuffix(BuildButtonStrip(_openButton, _openFolderButton));
        selectionGroup.Add(openActionsRow);

        var snippetGroup = PreferencesGroup.New();
        snippetGroup.SetTitle("Trecho");
        snippetGroup.SetDescription("Prévia do chunk selecionado.");

        var detailView = TextView.New();
        detailView.SetEditable(false);
        detailView.SetCursorVisible(false);
        detailView.SetWrapMode(WrapMode.WordChar);
        detailView.SetMonospace(true);
        _detailBuffer = detailView.GetBuffer();

        var detailScroller = ScrolledWindow.New();
        detailScroller.SetPolicy(PolicyType.Never, PolicyType.Automatic);
        detailScroller.SetMinContentHeight(380);
        detailScroller.SetVexpand(true);
        detailScroller.SetChild(detailView);
        snippetGroup.Add(detailScroller);

        page.Add(selectionGroup);
        page.Add(snippetGroup);
        return WrapPage(page);
    }

    private static Widget WrapPage(PreferencesPage page)
    {
        var clamp = Clamp.New();
        clamp.SetMaximumSize(1120);
        clamp.SetChild(page);

        var scrolledWindow = ScrolledWindow.New();
        scrolledWindow.SetPolicy(PolicyType.Never, PolicyType.Automatic);
        scrolledWindow.SetVexpand(true);
        scrolledWindow.SetChild(clamp);
        return scrolledWindow;
    }

    private static EntryRow CreateEntryRow(string title, string? initialValue = null)
    {
        var row = EntryRow.New();
        row.SetTitle(title);
        if (!string.IsNullOrWhiteSpace(initialValue))
        {
            row.SetText(initialValue);
        }

        return row;
    }

    private static ActionRow CreateInfoRow(string title, string subtitle, string? iconName = null)
    {
        var row = ActionRow.New();
        row.SetTitle(title);
        row.SetSubtitle(subtitle);
        row.SetSubtitleLines(4);

        if (!string.IsNullOrWhiteSpace(iconName))
        {
            var icon = Image.NewFromIconName(iconName);
            icon.SetValign(Align.Center);
            row.AddPrefix(icon);
        }

        return row;
    }

    private static Box BuildButtonStrip(params Button[] buttons)
    {
        var box = Box.New(Orientation.Horizontal, 6);
        box.AddCssClass("linked");

        foreach (var button in buttons)
        {
            box.Append(button);
        }

        return box;
    }

    private void BindEvents()
    {
        _queryEntry.OnApply += (_, _) => _ = SearchAsync();
        _queryEntry.OnEntryActivated += (_, _) => _ = SearchAsync();

        _searchButton.OnClicked += (_, _) => _ = SearchAsync();
        _updateButton.OnClicked += (_, _) => _ = StartIndexingAsync(false, "Atualização manual");
        _reindexButton.OnClicked += (_, _) => _ = StartIndexingAsync(true, "Reindexação completa");

        _openButton.OnClicked += (_, _) =>
        {
            var result = _selectedResult;
            if (result is null)
            {
                return;
            }

            if (!TryOpenPath(result.FilePath, false))
            {
                AppendActivity("Falha ao abrir item selecionado.");
                ShowToast("Falha ao abrir o item selecionado.");
            }
        };

        _openFolderButton.OnClicked += (_, _) =>
        {
            var result = _selectedResult;
            if (result is null)
            {
                return;
            }

            if (!TryOpenPath(result.FilePath, true))
            {
                AppendActivity("Falha ao abrir pasta do item selecionado.");
                ShowToast("Falha ao abrir a pasta do item selecionado.");
            }
        };

        _resultsList.OnRowSelected += (_, args) =>
        {
            SetSelectedResult(args.Row);

            if (args.Row is null || !_rowsByWidget.TryGetValue(args.Row, out var mapped))
            {
                return;
            }

            if (!TryOpenPath(mapped.FilePath, true))
            {
                AppendActivity("Falha ao abrir a localização do item selecionado.");
                ShowToast("Falha ao abrir a localização do item selecionado.");
            }
        };

        _window.OnCloseRequest += (_, _) =>
        {
            OnCloseRequested();
            return false;
        };
    }

    private void InitializeRows()
    {
        _statusRow.SetSubtitle(_statusText);
        _statsRow.SetSubtitle(_statsText);
        _modelRow.SetSubtitle(_modelText);
        _dependencyRow.SetSubtitle(_dependencyText);
        _rootRow.SetSubtitle(_rootText);
        _databaseRow.SetSubtitle(_databaseText);
        _currentFileRow.SetSubtitle(_currentFileText);
        _etaRow.SetSubtitle(_etaText);
        _resultsSummaryRow.SetSubtitle(_resultsSummaryText);
        _resultsStatusPage.SetDescription(_resultsSummaryText);
        _detailSelectionRow.SetSubtitle("Nenhum resultado selecionado.");
        _detailPathRow.SetSubtitle("-");
        _detailMetricsRow.SetSubtitle("-");
        _detailBuffer.SetText(_detailText, -1);
    }

    private async Task InitializeAsync()
    {
        var hadLegacyDatabase = DatabasePathResolver.GetLegacyDatabasePaths().Any(File.Exists);

        await RefreshStatsAsync();
        UpdateModelText();
        UpdateDependencyText();

        if (hadLegacyDatabase)
        {
            AppendActivity("Banco legado detectado; o sistema vai resetar para schema v3 automaticamente.");
            ShowToast("Banco legado detectado. O schema será atualizado automaticamente.");
        }

        if (Environment.GetEnvironmentVariable("NUVAFILE_DISABLE_WATCHER") != "1")
        {
            StartWatcher();
        }

        if (Environment.GetEnvironmentVariable("NUVAFILE_SKIP_STARTUP_INDEX") != "1")
        {
            _ = Task.Run(async () => await StartIndexingAsync(false, "Inicialização automática"));
        }
        else
        {
            SetStatusText("Inicialização pronta. Indexação automática desativada por variável de ambiente.");
        }
    }

    private async Task SearchAsync()
    {
        var query = _queryEntry.GetText().Trim();
        if (string.IsNullOrWhiteSpace(query))
        {
            ShowToast("Digite uma consulta antes de buscar.");
            return;
        }

        var searchOptions = BuildSearchOptions(query);
        SetStatusText($"Buscando por '{query}'");
        SetResultsSummaryText("Consultando o índice local...");
        UpdateResultsState(false, "Buscando", "Consultando o índice local.");
        var stopwatch = Stopwatch.StartNew();

        try
        {
            using var scope = _serviceProvider.CreateScope();
            var searchService = scope.ServiceProvider.GetRequiredService<SemanticSearchService>();
            var results = await searchService.SearchAsync(searchOptions, _shutdown.Token);
            stopwatch.Stop();

            await RunOnUiAsync(() =>
            {
                _resultsList.RemoveAll();
                _rowsByWidget.Clear();

                foreach (var result in results)
                {
                    var rowData = new SearchResultRow(result);
                    var row = CreateResultRow(rowData);
                    _rowsByWidget[row] = rowData;
                    _resultsList.Append(row);
                }

                _resultsList.SelectRow(null);
                SetSelectedResult(null);
            });

            SetStatusText($"Busca concluída em {stopwatch.ElapsedMilliseconds} ms com {results.Count} resultado(s)");
            SetResultsSummaryText(
                $"{results.Count} resultado(s) em {stopwatch.ElapsedMilliseconds} ms · modo {FormatSearchMode(searchOptions.SearchMode)}");

            if (results.Count == 0)
            {
                UpdateResultsState(false, "Nenhum resultado", $"Nada encontrado para '{query}'.");
            }
            else
            {
                UpdateResultsState(true, "Resultados carregados", $"Consulta '{query}' retornou {results.Count} item(ns).");
            }

            AppendActivity($"Busca '{query}' -> {results.Count} resultado(s) em {stopwatch.ElapsedMilliseconds}ms.");
        }
        catch (OperationCanceledException)
        {
            SetStatusText("Busca cancelada");
            SetResultsSummaryText("Busca cancelada.");
            UpdateResultsState(false, "Busca cancelada", "A operação foi interrompida.");
        }
        catch (Exception exception)
        {
            SetStatusText("Erro na busca");
            SetResultsSummaryText("Erro ao consultar o índice.");
            UpdateResultsState(false, "Erro na busca", exception.Message);
            AppendActivity($"Erro na busca: {exception.Message}");
            ShowToast("Erro ao executar a busca.");
        }
        finally
        {
            UpdateModelText();
        }
    }

    private SearchQueryOptions BuildSearchOptions(string query)
    {
        var kind = ParseAssetKind(_kindFilterEntry.GetText());
        var extension = NormalizeText(_extensionFilterEntry.GetText());
        var pathContains = NormalizeText(_pathFilterEntry.GetText());
        var modifiedFrom = ParseDate(_modifiedFromFilterEntry.GetText());
        var modifiedTo = ParseDate(_modifiedToFilterEntry.GetText());
        var sizeMin = ParseLong(_sizeMinFilterEntry.GetText());
        var sizeMax = ParseLong(_sizeMaxFilterEntry.GetText());
        var scoreMin = ParseDouble(_scoreMinFilterEntry.GetText());
        var sourceKind = NormalizeText(_sourceFilterEntry.GetText());

        var filters = new SearchFilters(
            kind,
            extension,
            pathContains,
            modifiedFrom,
            modifiedTo,
            sizeMin,
            sizeMax,
            sourceKind);

        return new SearchQueryOptions(
            query,
            ParseSortMode(_sortFilterEntry.GetText()),
            ParseSearchMode(_searchModeFilterEntry.GetText()),
            scoreMin,
            filters);
    }

    private static SearchMode ParseSearchMode(string value)
    {
        var normalized = value.Trim().ToLowerInvariant();
        return normalized switch
        {
            "lexical" => SearchMode.Lexical,
            "semantic" => SearchMode.Semantic,
            _ => SearchMode.Hybrid
        };
    }

    private static string FormatSearchMode(SearchMode mode)
    {
        return mode switch
        {
            SearchMode.Lexical => "lexical",
            SearchMode.Semantic => "semantic",
            _ => "hybrid"
        };
    }

    private static SearchSortMode ParseSortMode(string value)
    {
        var normalized = value.Trim().ToLowerInvariant();
        return normalized switch
        {
            "date" => SearchSortMode.LastWriteDesc,
            _ => SearchSortMode.Relevance
        };
    }

    private static AssetKind? ParseAssetKind(string value)
    {
        var normalized = value.Trim().ToLowerInvariant();
        return normalized switch
        {
            "file" => AssetKind.File,
            "folder" => AssetKind.Folder,
            _ => null
        };
    }

    private static DateTime? ParseDate(string value)
    {
        var normalized = value.Trim();
        if (normalized.Length == 0)
        {
            return null;
        }

        return DateTime.TryParse(normalized, out var parsed)
            ? DateTime.SpecifyKind(parsed, DateTimeKind.Utc)
            : null;
    }

    private static long? ParseLong(string value)
    {
        var normalized = value.Trim();
        if (normalized.Length == 0)
        {
            return null;
        }

        return long.TryParse(normalized, out var parsed) ? parsed : null;
    }

    private static double? ParseDouble(string value)
    {
        var normalized = value.Trim();
        if (normalized.Length == 0)
        {
            return null;
        }

        return double.TryParse(
            normalized,
            System.Globalization.NumberStyles.Float,
            System.Globalization.CultureInfo.InvariantCulture,
            out var parsed)
            ? parsed
            : null;
    }

    private static string? NormalizeText(string value)
    {
        var trimmed = value.Trim();
        return trimmed.Length == 0 ? null : trimmed;
    }

    private ListBoxRow CreateResultRow(SearchResultRow result)
    {
        var row = ListBoxRow.New();
        row.SetActivatable(true);
        row.SetSelectable(true);

        var content = ActionRow.New();
        content.SetTitle(result.TitleText);
        content.SetSubtitle($"{result.PathText}\n{result.MetricsText}\n{result.SnippetText}");
        content.SetSubtitleLines(6);

        var icon = Image.NewFromIconName(result.KindIconName);
        icon.SetValign(Align.Start);
        content.AddPrefix(icon);

        row.SetChild(content);
        return row;
    }

    private void SetSelectedResult(ListBoxRow? row)
    {
        if (row is null || !_rowsByWidget.TryGetValue(row, out var mapped))
        {
            _selectedResult = null;
            _detailSelectionRow.SetSubtitle("Nenhum resultado selecionado.");
            _detailPathRow.SetSubtitle("-");
            _detailMetricsRow.SetSubtitle("-");
            _detailText = "Selecione um resultado na página Buscar para inspecionar o trecho.";
            _detailBuffer.SetText(_detailText, -1);
            _openButton.SetSensitive(false);
            _openFolderButton.SetSensitive(false);
            return;
        }

        _selectedResult = mapped;
        _detailSelectionRow.SetSubtitle($"{mapped.KindText} · {mapped.FileName}");
        _detailPathRow.SetSubtitle(mapped.FilePath);
        _detailMetricsRow.SetSubtitle(mapped.MetricsText);
        _detailText = mapped.SnippetText;
        _detailBuffer.SetText(_detailText, -1);
        _openButton.SetSensitive(true);
        _openFolderButton.SetSensitive(true);
    }

    private async Task StartIndexingAsync(bool reindex, string trigger)
    {
        if (!await _indexingGate.WaitAsync(0, _shutdown.Token))
        {
            AppendActivity("Indexação já está em andamento.");
            ShowToast("Já existe uma indexação em andamento.");
            return;
        }

        _isIndexing = true;
        _indexingStartedUtc = DateTime.UtcNow;
        _lastProgressUiUpdateUtc = DateTime.MinValue;
        _lastProgressLoggedProcessed = 0;
        SetStatusText(reindex ? "Reindexação completa em andamento" : "Indexação incremental em andamento");
        SetEtaText("Estimando tempo restante...");
        SetActionButtonsEnabled(false);
        StartProgressAnimation();
        AppendActivity($"{trigger}: início.");

        var progress = new Progress<IndexingProgressUpdate>(update =>
        {
            var now = DateTime.UtcNow;
            var shouldRefreshUi =
                (now - _lastProgressUiUpdateUtc).TotalMilliseconds >= 300 ||
                update.Stage is "completed" or "error";

            if (shouldRefreshUi)
            {
                _lastProgressUiUpdateUtc = now;
                PostToUi(() =>
                {
                    var currentName = string.IsNullOrWhiteSpace(update.CurrentFilePath)
                        ? update.Stage
                        : Path.GetFileName(update.CurrentFilePath);
                    var totalEntries = Math.Max(update.TotalEntries, update.ProcessedFiles);
                    var progressFraction = totalEntries > 0
                        ? Math.Clamp((double)update.ProcessedFiles / totalEntries, 0d, 1d)
                        : 0d;

                    _currentFileText = currentName;
                    _currentFileRow.SetSubtitle(_currentFileText);

                    _statusText =
                        $"{update.Stage} · {update.ProcessedFiles}/{totalEntries} processados · +{update.Added} ~{update.Updated} ={update.Skipped} !{update.Errors}";
                    _statusRow.SetSubtitle(_statusText);
                    _indexingProgressBar.SetFraction(progressFraction);
                    _etaText = BuildEtaText(update.ProcessedFiles, totalEntries, update.Stage);
                    _etaRow.SetSubtitle(_etaText);
                });
            }

            var shouldLog =
                update.ProcessedFiles - _lastProgressLoggedProcessed >= 80 ||
                update.Stage is "completed" or "error";

            if (shouldLog)
            {
                _lastProgressLoggedProcessed = update.ProcessedFiles;
                AppendActivity(
                    $"[{update.Stage}] processados={update.ProcessedFiles} +{update.Added} ~{update.Updated} ={update.Skipped} !{update.Errors}");
            }
        });

        try
        {
            using var scope = _serviceProvider.CreateScope();
            var indexingService = scope.ServiceProvider.GetRequiredService<FileIndexingService>();
            var searchCache = scope.ServiceProvider.GetRequiredService<SearchIndexCache>();

            var result = await Task.Run(
                async () => reindex
                    ? await indexingService.ReindexAsync(progress, _shutdown.Token)
                    : await indexingService.IndexIncrementalAsync(progress, _shutdown.Token),
                _shutdown.Token);

            searchCache.Invalidate();

            AppendActivity($"Indexação concluída. +{result.Added} ~{result.Updated} ={result.Skipped} -{result.Deleted} !{result.Errors} em {result.Duration.TotalSeconds:F1}s.");
            SetStatusText("Pronto para busca");
            SetEtaText($"Concluído em {FormatDuration(result.Duration)}");

            _currentFileText = "Nenhum arquivo em processamento";
            await RunOnUiAsync(() => _currentFileRow.SetSubtitle(_currentFileText));

            await RefreshStatsAsync();
            ShowToast(reindex ? "Reindexação concluída." : "Indexação incremental concluída.");
        }
        catch (OperationCanceledException)
        {
            SetStatusText("Indexação cancelada");
            SetEtaText("Indexação cancelada");
        }
        catch (Exception exception)
        {
            SetStatusText("Erro na indexação");
            SetEtaText("Não foi possível estimar o tempo restante");
            AppendActivity($"Erro na indexação: {exception.Message}");
            ShowToast("Erro durante a indexação.");
        }
        finally
        {
            _isIndexing = false;
            _indexingStartedUtc = DateTime.MinValue;
            SetActionButtonsEnabled(true);
            StopProgressAnimation();
            UpdateModelText();
            _indexingGate.Release();
        }
    }

    private void StartProgressAnimation()
    {
        PostToUi(() => _indexingProgressBar.SetFraction(0));
    }

    private void StopProgressAnimation()
    {
        PostToUi(() => _indexingProgressBar.SetFraction(0));
    }

    private void SetActionButtonsEnabled(bool enabled)
    {
        PostToUi(() =>
        {
            _updateButton.SetSensitive(enabled);
            _reindexButton.SetSensitive(enabled);
        });
    }

    private async Task RefreshStatsAsync()
    {
        try
        {
            using var scope = _serviceProvider.CreateScope();
            var repository = scope.ServiceProvider.GetRequiredService<IAssetRepository>();
            await repository.InitializeAsync(_shutdown.Token);
            var stats = await repository.GetStatsAsync(_shutdown.Token);

            _statsText =
                $"Itens {stats.AssetCount} · Arquivos {stats.FileCount} · Pastas {stats.FolderCount} · Chunks {stats.ChunkCount} · Última indexação UTC {(stats.LastIndexedAtUtc?.ToString("u") ?? "n/a")}";

            await RunOnUiAsync(() => _statsRow.SetSubtitle(_statsText));
        }
        catch (Exception exception)
        {
            AppendActivity($"Falha ao atualizar estatísticas: {exception.Message}");
        }
    }

    private void UpdateModelText()
    {
        try
        {
            var embedding = _serviceProvider.GetRequiredService<IEmbeddingGenerator>();
            _modelText = embedding is OpenSourceEmbeddingGenerator openSource
                ? openSource.GetProviderState()
                : embedding.GetType().Name;
        }
        catch (Exception exception)
        {
            _modelText = $"erro ({exception.Message})";
        }

        PostToUi(() => _modelRow.SetSubtitle(_modelText));
    }

    private void UpdateDependencyText()
    {
        try
        {
            var extractor = _serviceProvider.GetRequiredService<IContentExtractor>();
            var dependency = extractor.GetDependenciesStatus();
            _dependencyText = dependency.ToSummaryText();
        }
        catch (Exception exception)
        {
            _dependencyText = $"erro ({exception.Message})";
        }

        PostToUi(() => _dependencyRow.SetSubtitle(_dependencyText));
    }

    private void StartWatcher()
    {
        if (!Directory.Exists(_options.RootPath))
        {
            return;
        }

        _watchDebounceTimer = new Timer(_ =>
        {
            _ = Task.Run(async () =>
            {
                if (Interlocked.Exchange(ref _pendingWatchChanges, 0) == 0)
                {
                    return;
                }

                if (_isIndexing)
                {
                    ScheduleWatcherRun();
                    return;
                }

                await StartIndexingAsync(false, "Mudanças no sistema de arquivos");
            });
        });

        _watcher = new FileSystemWatcher(_options.RootPath)
        {
            IncludeSubdirectories = true,
            NotifyFilter = NotifyFilters.FileName |
                           NotifyFilters.DirectoryName |
                           NotifyFilters.LastWrite |
                           NotifyFilters.Size |
                           NotifyFilters.CreationTime
        };

        _watcher.Changed += (_, args) => OnWatcherEvent(args.FullPath);
        _watcher.Created += (_, args) => OnWatcherEvent(args.FullPath);
        _watcher.Deleted += (_, args) => OnWatcherEvent(args.FullPath);
        _watcher.Renamed += (_, args) =>
        {
            OnWatcherEvent(args.FullPath);
            OnWatcherEvent(args.OldFullPath);
        };
        _watcher.Error += (_, _) => ScheduleWatcherRun();
        _watcher.EnableRaisingEvents = true;

        AppendActivity("Watcher de alterações iniciado.");
    }

    private void OnWatcherEvent(string fullPath)
    {
        if (ShouldIgnoreWatcherPath(fullPath))
        {
            return;
        }

        ScheduleWatcherRun();
    }

    private void ScheduleWatcherRun()
    {
        Interlocked.Exchange(ref _pendingWatchChanges, 1);
        _watchDebounceTimer?.Change(TimeSpan.FromSeconds(2), Timeout.InfiniteTimeSpan);
    }

    private bool ShouldIgnoreWatcherPath(string fullPath)
    {
        if (string.IsNullOrWhiteSpace(fullPath))
        {
            return true;
        }

        var normalizedPath = Path.GetFullPath(fullPath);
        var databaseDirectory = Path.GetDirectoryName(DatabasePathResolver.GetDatabasePath()) ?? string.Empty;

        if (!string.IsNullOrWhiteSpace(databaseDirectory) &&
            normalizedPath.StartsWith(databaseDirectory, OperatingSystem.IsWindows()
                ? StringComparison.OrdinalIgnoreCase
                : StringComparison.Ordinal))
        {
            return true;
        }

        if (_options.IgnoreHidden && ContainsHiddenSegment(normalizedPath))
        {
            return true;
        }

        var relative = Path.GetRelativePath(_options.RootPath, normalizedPath)
            .Replace('\\', '/')
            .Trim('/');

        foreach (var excluded in _options.ExcludeDirectories)
        {
            var normalizedExcluded = excluded.Replace('\\', '/').Trim('/');
            if (string.IsNullOrWhiteSpace(normalizedExcluded))
            {
                continue;
            }

            if (relative.Equals(normalizedExcluded, StringComparison.OrdinalIgnoreCase) ||
                relative.StartsWith($"{normalizedExcluded}/", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static bool ContainsHiddenSegment(string fullPath)
    {
        var parts = fullPath.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries);
        foreach (var part in parts)
        {
            if (part.StartsWith(".", StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private void AppendActivity(string text)
    {
        var line = $"[{DateTime.Now:HH:mm:ss}] {text}";
        _activityQueue.Enqueue(line);

        while (_activityQueue.Count > 500)
        {
            _activityQueue.TryDequeue(out _);
        }

        PostToUi(() =>
        {
            lock (_activityLock)
            {
                _activityLines.Clear();
                foreach (var item in _activityQueue)
                {
                    _activityLines.Enqueue(item);
                }

                _activityText = string.Join(Environment.NewLine, _activityLines);
                _activityBuffer.SetText(_activityText, -1);
            }
        });
    }

    private void SetStatusText(string text)
    {
        _statusText = text;
        PostToUi(() => _statusRow.SetSubtitle(_statusText));
    }

    private void SetEtaText(string text)
    {
        _etaText = text;
        PostToUi(() => _etaRow.SetSubtitle(_etaText));
    }

    private void SetResultsSummaryText(string text)
    {
        _resultsSummaryText = text;
        PostToUi(() => _resultsSummaryRow.SetSubtitle(_resultsSummaryText));
    }

    private void UpdateResultsState(bool hasResults, string title, string description)
    {
        PostToUi(() =>
        {
            _resultsStatusPage.SetTitle(title);
            _resultsStatusPage.SetDescription(description);
            _resultsContentStack.SetVisibleChildName(hasResults ? "results" : "empty");
        });
    }

    private void ShowToast(string message)
    {
        PostToUi(() => _toastOverlay.AddToast(Toast.New(message)));
    }

    private string BuildEtaText(int processedFiles, int totalEntries, string stage)
    {
        if (stage == "completed")
        {
            return "Indexação concluída";
        }

        if (totalEntries <= 0)
        {
            return "Nada para indexar";
        }

        if (processedFiles <= 0 || _indexingStartedUtc == DateTime.MinValue)
        {
            return $"Estimando... 0/{totalEntries}";
        }

        var elapsed = DateTime.UtcNow - _indexingStartedUtc;
        if (elapsed <= TimeSpan.FromSeconds(1))
        {
            return $"Estimando... {processedFiles}/{totalEntries}";
        }

        var remainingEntries = Math.Max(0, totalEntries - processedFiles);
        if (remainingEntries == 0)
        {
            return "Finalizando...";
        }

        var rate = processedFiles / elapsed.TotalSeconds;
        if (rate <= 0.01d || double.IsNaN(rate) || double.IsInfinity(rate))
        {
            return $"Estimando... {processedFiles}/{totalEntries}";
        }

        var eta = TimeSpan.FromSeconds(remainingEntries / rate);
        var completionTime = DateTime.Now.Add(eta);
        return $"Faltam {FormatDuration(eta)} · termina por volta de {completionTime:HH:mm:ss}";
    }

    private static string FormatDuration(TimeSpan duration)
    {
        if (duration.TotalHours >= 1)
        {
            return $"{(int)duration.TotalHours}h {duration.Minutes}m";
        }

        if (duration.TotalMinutes >= 1)
        {
            return $"{duration.Minutes}m {duration.Seconds}s";
        }

        return $"{Math.Max(0, duration.Seconds)}s";
    }

    private void PostToUi(Action action)
    {
        GLib.MainContext.Default().InvokeFull(GLib.Constants.PRIORITY_DEFAULT, () =>
        {
            action();
            return false;
        });
    }

    private Task RunOnUiAsync(Action action)
    {
        var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        GLib.MainContext.Default().InvokeFull(GLib.Constants.PRIORITY_DEFAULT, () =>
        {
            try
            {
                action();
                completion.SetResult(true);
            }
            catch (Exception exception)
            {
                completion.SetException(exception);
            }

            return false;
        });

        return completion.Task;
    }

    private void OnCloseRequested()
    {
        _shutdown.Cancel();

        if (_watcher is not null)
        {
            _watcher.EnableRaisingEvents = false;
            _watcher.Dispose();
            _watcher = null;
        }

        _watchDebounceTimer?.Dispose();
        _watchDebounceTimer = null;

    }

    private static bool TryOpenPath(string path, bool revealFolder)
    {
        var normalizedPath = Path.GetFullPath(path);

        try
        {
            if (OperatingSystem.IsWindows())
            {
                if (revealFolder && File.Exists(normalizedPath))
                {
                    Process.Start(new ProcessStartInfo
                    {
                        FileName = "explorer.exe",
                        Arguments = $"/select,{normalizedPath}",
                        UseShellExecute = false,
                        CreateNoWindow = true
                    });

                    return true;
                }

                Process.Start(new ProcessStartInfo
                {
                    FileName = "explorer.exe",
                    Arguments = revealFolder && File.Exists(normalizedPath)
                        ? Path.GetDirectoryName(normalizedPath) ?? normalizedPath
                        : normalizedPath,
                    UseShellExecute = false,
                    CreateNoWindow = true
                });

                return true;
            }

            if (OperatingSystem.IsMacOS())
            {
                var startInfo = new ProcessStartInfo
                {
                    FileName = "open",
                    UseShellExecute = false,
                    CreateNoWindow = true
                };

                if (revealFolder && File.Exists(normalizedPath))
                {
                    startInfo.ArgumentList.Add("-R");
                    startInfo.ArgumentList.Add(normalizedPath);
                }
                else
                {
                    var target = revealFolder && File.Exists(normalizedPath)
                        ? Path.GetDirectoryName(normalizedPath) ?? normalizedPath
                        : normalizedPath;
                    startInfo.ArgumentList.Add(target);
                }

                Process.Start(startInfo);
                return true;
            }

            var linuxTarget = revealFolder && File.Exists(normalizedPath)
                ? Path.GetDirectoryName(normalizedPath) ?? normalizedPath
                : normalizedPath;

            var linuxStartInfo = new ProcessStartInfo
            {
                FileName = "xdg-open",
                UseShellExecute = false,
                CreateNoWindow = true
            };
            linuxStartInfo.ArgumentList.Add(linuxTarget);
            Process.Start(linuxStartInfo);
            return true;
        }
        catch
        {
            return false;
        }
    }
}

public sealed class SearchResultRow
{
    public SearchResultRow(SemanticSearchResult result)
    {
        KindText = result.AssetKind == AssetKind.Folder ? "Pasta" : "Arquivo";
        KindIconName = result.AssetKind == AssetKind.Folder ? "folder-symbolic" : "text-x-generic-symbolic";
        FileName = result.FileName;
        FilePath = result.FilePath;
        SnippetText = string.IsNullOrWhiteSpace(result.Snippet) ? "Sem trecho disponível." : result.Snippet;
        var extensionText = string.IsNullOrWhiteSpace(result.Extension) ? "sem extensão" : result.Extension;
        TitleText = result.FileName;
        PathText = result.FilePath;
        MetricsText =
            $"{KindText} · Relevância {result.Score:P0} · Semântico {result.SemanticScore:P0} · Lexical {result.LexicalScore:P0} · Ext {extensionText} · Mod {result.LastWriteUtc:u}";
    }

    public string KindText { get; }
    public string KindIconName { get; }
    public string FileName { get; }
    public string FilePath { get; }
    public string SnippetText { get; }
    public string TitleText { get; }
    public string PathText { get; }
    public string MetricsText { get; }
}
