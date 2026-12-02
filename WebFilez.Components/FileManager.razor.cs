using System.Text.Json;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Localization;
using WebFilez.Components.Infrastructure;
using WebFilez.Components.Localization;
using WebFilez.Components.Parts;
using WebFilez.Components.Shared;

namespace WebFilez.Components;

/// <summary>
/// The file manager. Works as a full file manager, or as a file picker when
/// <see cref="SelectionMode"/> is <c>single</c> or <c>multiple</c>. Parameters are strings and
/// booleans so the same component can be registered as the <c>&lt;wf-file-manager&gt;</c>
/// custom element.
/// </summary>
public sealed partial class FileManager
{
    private enum SearchScope
    {
        Folder,
        Root,
        All,
    }

    private (ListingViewMode Mode, string Icon, string Label)[] ViewModes =>
    [
        (ListingViewMode.Tiles, "grid", Text["View.Tiles"]),
        (ListingViewMode.List, "list", Text["View.List"]),
        (ListingViewMode.Compact, "compact", Text["View.Compact"]),
    ];

    private (KindFilter Filter, string Icon, string Label)[] KindFilters =>
    [
        (KindFilter.All, "folder", Text["Kind.All"]),
        (KindFilter.Images, "image", Text["Kind.Images"]),
        (KindFilter.Documents, "file-text", Text["Kind.Documents"]),
        (KindFilter.Media, "music", Text["Kind.Media"]),
        (KindFilter.Archives, "archive", Text["Kind.Archives"]),
    ];

    private readonly HashSet<string> selection = new(StringComparer.Ordinal);
    private readonly List<UploadTray.UploadProgress> uploads = [];
    private readonly ToastService toasts = new();

    private WebFilezInterop interop = default!;
    private WebFilezUrls urls = default!;
    private DotNetObjectReference<FileManager>? callbackReference;
    private ElementReference rootElement;
    private ElementReference listingElement;
    private bool isAttached;

    private IReadOnlyList<FileRootDto> roots = [];
    private string? rootId;
    private DirectoryListingDto? listing;
    private string? appliedKind;
    private bool kindLocked;
    private string? loadError;
    private (string? Root, string? Path, string? BasePath)? appliedParameters;

    private ListingViewMode viewMode;
    private ListingSortField sortBy = ListingSortField.Name;
    private bool descending;
    private bool showHidden;
    private string filter = string.Empty;
    private KindFilter kindFilter;
    private int pageSize = 500;
    private SearchScope searchScope;
    private SearchResultDto? searchResults;
    private int searchVersion;
    private string? searchError;
    private string? activeKey;
    private string? dragRootId;
    private bool dragCanMove;

    private string? rangeAnchor;
    private bool isTreeOpen = true;
    private bool isInfoOpen;
    private bool isLanguageOpen;
    private FileDetailDto? detail;
    private string? openMenu;

    private IReadOnlyList<MenuEntry>? contextMenu;
    private double menuX;
    private double menuY;

    private Clipboard? clipboard;
    private FileSystemItemDto? previewItem;
    private string? previewRoot;
    private string? editorsSelectionKey;
    private IReadOnlyList<FileEditor> matchedEditors = [];
    private IReadOnlyList<string>? dragPaths;

    private FolderTree? tree;
    private TextEditorDialog? editor;
    private PromptDialog? prompt;
    private ConfirmDialog? confirm;

    [Inject] private IFileManagerService Service { get; set; } = default!;

    [Inject] private IJSRuntime JS { get; set; } = default!;

    [Inject] private NavigationManager Navigation { get; set; } = default!;

    [Inject] private WebFilezApiAddress ApiAddress { get; set; } = default!;

    [Inject] private IServiceProvider Services { get; set; } = default!;

    /// <summary>The root to open. Defaults to the first root the caller can browse.</summary>
    [Parameter] public string? Root { get; set; }

    /// <summary>The folder to open within <see cref="Root"/>.</summary>
    [Parameter] public string? Path { get; set; }

    /// <summary>
    /// The highest folder this instance can show, inside <see cref="Root"/>. The up button,
    /// breadcrumbs, folder tree and search stop here, and the server refuses any path above it
    /// for this instance, including uploads, downloads and thumbnails. Empty means the whole root.
    /// Use it when a shared root should open as if a subfolder were the root, such as one
    /// tenant's folder. On the server the component issues the token that enforces this. A
    /// WebAssembly host passes that token as <see cref="ScopeToken"/>.
    /// </summary>
    [Parameter] public string? BasePath { get; set; }

    /// <summary>
    /// A token from <see cref="IFileScopeProtector"/> for a WebAssembly host, which cannot mint
    /// one. Ignored when this component is rendered on the server: it mints its own from
    /// <see cref="BasePath"/>.
    /// </summary>
    [Parameter] public string? ScopeToken { get; set; }

    /// <summary><c>light</c>, <c>dark</c>, <c>auto</c> (follow the OS) or <c>bootstrap</c> (follow the page's Bootstrap 5.3 colours).</summary>
    [Parameter] public string Theme { get; set; } = Constants.Themes.Light;

    /// <summary>Initial layout: <c>tiles</c>, <c>list</c> or <c>compact</c>. The user's last choice wins once made.</summary>
    [Parameter] public string? View { get; set; }

    /// <summary>Any CSS height. The component fills it and scrolls inside.</summary>
    [Parameter] public string Height { get; set; } = "600px";

    /// <summary>
    /// <c>none</c> for a plain file manager; <c>single</c> or <c>multiple</c> to act as a picker,
    /// with a Select button that raises <see cref="OnSelected"/> and the <c>wf-selected</c> DOM event.
    /// </summary>
    [Parameter] public string SelectionMode { get; set; } = Constants.SelectionModes.None;

    /// <summary>In picker mode, which files may be picked, as an HTML <c>accept</c> list: <c>image/*,.pdf</c>.</summary>
    [Parameter] public string? Accept { get; set; }

    /// <summary>
    /// Fixes the listing to one kind: <c>images</c>, <c>documents</c>, <c>media</c>, <c>archives</c>,
    /// <c>folders</c> (or <c>folder</c>), or <c>all</c>. Folders stay visible for every kind except
    /// <c>folders</c>, which shows directories only. While this is set the type buttons are hidden.
    /// </summary>
    [Parameter] public string? Kind { get; set; }

    /// <summary>The Select button's text in picker mode. The default is Select.</summary>
    [Parameter] public string SelectLabel { get; set; } = "Select";

    /// <summary>Whether the folder tree is shown. The default is on.</summary>
    [Parameter] public bool ShowTree { get; set; } = true;

    /// <summary>Hides every action that changes files. The server's permissions still apply either way.</summary>
    [Parameter] public bool ReadOnly { get; set; }

    /// <summary>CSS classes added to the root element.</summary>
    [Parameter] public string? Class { get; set; }

    /// <summary>
    /// IETF language tag, such as <c>fr-CA</c>. Empty follows the saved choice, then the UI culture, and shows the language menu.
    /// A value locks this instance to that language and hides the menu.
    /// </summary>
    [Parameter] public string? Language { get; set; }

    /// <summary>
    /// Which registered editors this file manager offers, and for which files.
    /// <c>images:.jpg,.png|annotate:.webp</c> uses those editors for those types.
    /// An id with no accept list keeps the types it registered. Empty offers every registered editor.
    /// </summary>
    [Parameter] public string? Editors { get; set; }

    /// <summary>Raised by the Select button in picker mode.</summary>
    [Parameter] public EventCallback<IReadOnlyList<SelectedFile>> OnSelected { get; set; }

    /// <summary>Raised after the open folder changes.</summary>
    [Parameter] public EventCallback<FileLocation> OnNavigated { get; set; }

    /// <summary>Attributes that were not matched to a parameter, written onto the root element.</summary>
    [Parameter(CaptureUnmatchedValues = true)] public IReadOnlyDictionary<string, object>? AdditionalAttributes { get; set; }

    private string CurrentPath => listing?.Path ?? VirtualPath.Normalize(Path);

    /// <summary>The folder this instance cannot navigate above. <see cref="Constants.RootPath"/> when it isn't confined.</summary>
    private string Floor => string.IsNullOrWhiteSpace(BasePath) ? Constants.RootPath : VirtualPath.Normalize(BasePath);

    private bool IsConfined => Floor != Constants.RootPath;

    private bool IsAtFloor => CurrentPath.Equals(Floor, StringComparison.OrdinalIgnoreCase);

    private IReadOnlyList<BreadcrumbDto> VisibleBreadcrumbs =>
        listing is null ? [] : listing.Breadcrumbs.Where(crumb => IsWithinBase(crumb.Path)).ToList();

    private string? CurrentPublicUrl => urls.Public(listing?.PublicUrl);

    private bool IsPicker => SelectionMode is Constants.SelectionModes.Single or Constants.SelectionModes.Multiple;

    private IWebFilezLocalizer Locales => Services.GetService<IWebFilezLocalizer>() ?? WebFilezLocaleCatalog.Shared;

    private WebFilezText text = WebFilezText.English;

    private WebFilezText Text => text;

    private string? appliedLanguageParameter;

    private bool ShowingSearch => searchScope != SearchScope.Folder && !string.IsNullOrWhiteSpace(filter);

    private ListingEntry? menuAnchor;

    private IReadOnlyList<ListingEntry> SelectedRows()
    {
        var rows = Rows().Where(row => selection.Contains(row.Key)).ToList();

        // A folder chosen from the tree is not in the open listing, so the menu still has to see it.
        if (menuAnchor is not null && selection.Contains(menuAnchor.Key) && rows.All(row => row.Key != menuAnchor.Key))
        {
            rows.Add(menuAnchor);
        }

        return rows;
    }

    private IReadOnlyList<FileSystemItemDto> SelectedItems
    {
        get
        {
            var rows = SelectedRows();
            return rows.Select(row => row.RootId).Distinct(StringComparer.OrdinalIgnoreCase).Count() > 1
                ? []
                : rows.Select(row => row.Item).ToList();
        }
    }

    private string? ActionRootId
    {
        get
        {
            var roots = SelectedRows().Select(row => row.RootId).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            return roots.Count switch
            {
                0 => rootId,
                1 => roots[0],
                _ => null,
            };
        }
    }

    private string DetailRootId => SelectedRows() is [var only] ? only.RootId : rootId ?? string.Empty;

    private long? selectionSize;
    private bool selectionSizePending;
    private bool selectionIncludesFolders;
    private int selectionFileCount;
    private int selectionSizeVersion;

    private FileSystemItemDto? DetailItem => SelectedRows() is [var only] ? only.Item : null;

    private IReadOnlySet<string> CutPaths
    {
        get
        {
            if (clipboard is not { IsCut: true } clip)
            {
                return EmptySet;
            }

            return Rows()
                .Where(row => row.RootId == clip.RootId && clip.Paths.Contains(row.Item.Path))
                .Select(row => row.Key)
                .ToHashSet(StringComparer.Ordinal);
        }
    }

    private static readonly HashSet<string> EmptySet = [];

    private IReadOnlyList<FileSystemItemDto> PreviewableItems =>
        Rows().Where(row => row.RootId == (previewRoot ?? rootId) && FileKinds.IsMedia(row.Item.Kind)).Select(row => row.Item).ToList();

    private bool CanShowHidden => roots.Any(r => r.Id == rootId && r.CanShowHiddenFiles);

    private bool UndoSupported => UndoSupportedFor(rootId);

    private bool UndoSupportedFor(string? id) =>
        id is not null && roots.Any(root => string.Equals(root.Id, id, StringComparison.OrdinalIgnoreCase) && root.SupportsUndo);

    private bool CanConfirmSelection =>
        selection.Count > 0
        && (SelectionMode == Constants.SelectionModes.Multiple || selection.Count == 1)
        && SelectedItems.All(IsSelectable);

    private string PickerHint => string.IsNullOrWhiteSpace(Accept)
        ? Text[SelectionMode == Constants.SelectionModes.Multiple ? "Status.ChooseFiles" : "Status.ChooseFile"]
        : Text.Format(
            "Status.ChooseTyped",
            Text[SelectionMode == Constants.SelectionModes.Multiple ? "Status.Files" : "Status.AFile"],
            Accept);

    /// <inheritdoc/>
    protected override void OnInitialized()
    {
        interop = new WebFilezInterop(JS);
        urls = new WebFilezUrls(Navigation, ApiAddress);
        viewMode = ParseView(View);
        text = ResolveText(string.IsNullOrWhiteSpace(Language) ? CultureInfo.CurrentUICulture.Name : Language);
        appliedLanguageParameter = string.IsNullOrWhiteSpace(Language) ? null : Language;
    }

    /// <inheritdoc/>
    protected override async Task OnParametersSetAsync()
    {
        ApplyHostLanguage();
        bool kindChanged = UpdateKind();
        ApplyScope();

        // Only a change the host made moves the component. Re-rendering with the same Root and
        // Path must not throw the user back to where they started.
        if (appliedParameters == (Root, Path, BasePath))
        {
            if (kindChanged && rootId is not null && listing is not null)
            {
                await RefreshViewAsync();
            }

            return;
        }

        appliedParameters = (Root, Path, BasePath);

        if (roots.Count == 0)
        {
            var result = await Service.GetRootsAsync();
            if (!result.IsSuccess)
            {
                loadError = result.GetDisplayMessage();
                return;
            }

            roots = result.Value;
        }

        string? requested = roots.FirstOrDefault(r => string.Equals(r.Id, Root, StringComparison.OrdinalIgnoreCase))?.Id;
        rootId = requested ?? roots.FirstOrDefault()?.Id;

        if (rootId is null)
        {
            loadError = Text["Error.NoFolders"];
            return;
        }

        if (IsConfined && searchScope == SearchScope.All)
        {
            searchScope = SearchScope.Root;
        }

        ApplyScope();
        await OpenAsync(rootId, VirtualPath.Normalize(Path), notify: false);
        if (rootId is not null && listing is not null)
        {
            navigation.Reset(new History.BrowsePlace(rootId, listing.Path));
        }
    }

    /// <summary>
    /// Tells the in-process service, and the browser calls that carry a token, which folder this
    /// instance may not leave. A server render mints the token. A WebAssembly host supplies one.
    /// </summary>
    private void ApplyScope()
    {
        string? token = CurrentScopeToken();
        urls.ScopeToken = token;

        if (Services.GetService<Http.FileScopeToken>() is { } holder)
        {
            holder.Value = token;
        }

        Services.GetService<FileScope>()?.Confine(IsConfined ? rootId : null, IsConfined ? Floor : null);
    }

    private string? CurrentScopeToken()
    {
        if (!string.IsNullOrWhiteSpace(ScopeToken))
        {
            return ScopeToken;
        }

        return IsConfined ? Services.GetService<IFileScopeProtector>()?.Protect(rootId, Floor) : null;
    }

    private bool IsWithinBase(string path) => VirtualPath.IsSameOrUnder(VirtualPath.Normalize(path), Floor);

    /// <inheritdoc/>
    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (firstRender)
        {
            callbackReference = DotNetObjectReference.Create(this);
            await interop.AttachAsync(rootElement, listingElement, callbackReference);
            isAttached = true;

            if (await interop.GetStoredAsync("view") is { } stored && Enum.TryParse(stored, out ListingViewMode storedMode) && storedMode != viewMode)
            {
                viewMode = storedMode;
                StateHasChanged();
            }

            if (string.IsNullOrWhiteSpace(Language) && await interop.GetStoredAsync("lang") is { Length: > 0 } storedLanguage)
            {
                text = ResolveText(storedLanguage);
                StateHasChanged();
            }

            await LoadPlacesAsync();
            await RestoreRememberedAsync();
        }

        await RefreshMatchedEditorsAsync();
    }

    private void ApplyHostLanguage()
    {
        if (string.IsNullOrWhiteSpace(Language) || appliedLanguageParameter == Language)
        {
            return;
        }

        appliedLanguageParameter = Language;
        text = ResolveText(Language);
    }

    private WebFilezText ResolveText(string? tag) =>
        Locales.Resolve(tag, Services.GetService<IStringLocalizer>());

    private string SelectText =>
        string.IsNullOrWhiteSpace(SelectLabel) || SelectLabel == "Select"
            ? Text["Picker.Select"]
            : SelectLabel;

    private async Task SetLanguageAsync(string tag)
    {
        text = ResolveText(tag);
        isLanguageOpen = false;
        if (string.IsNullOrWhiteSpace(Language))
        {
            await interop.SetStoredAsync("lang", text.Language);
        }
    }

    private void ToggleLanguage()
    {
        openMenu = null;
        isLanguageOpen = !isLanguageOpen;
        if (isLanguageOpen)
        {
            isInfoOpen = false;
        }
    }

    // ------------------------------------------------------------------ navigation

    private async Task NavigateAsync(string targetRoot, string path)
    {
        if (IsConfined && rootId is not null && !targetRoot.Equals(rootId, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        if (ShowingSearch)
        {
            await LeaveSearchAsync();
        }

        History.BrowsePlace? leaving = rootId is null ? null : new History.BrowsePlace(rootId, CurrentPath);
        await OpenAsync(targetRoot, path, notify: true);
        RememberVisit(leaving);
    }

    private async Task OpenAsync(string targetRoot, string path, bool notify)
    {
        rootId = targetRoot;
        ApplyScope();
        path = IsWithinBase(path) ? VirtualPath.Normalize(path) : Floor;
        selection.Clear();
        rangeAnchor = null;
        detail = null;
        previewItem = null;
        contextMenu = null;
        pageSize = 500;

        await LoadAsync(path);

        if (listing is not null && rootId is not null)
        {
            await RememberRecentAsync(rootId, listing.Path);
        }

        if (notify && listing is not null)
        {
            var location = new FileLocation(listing.RootId, listing.Path, urls.Public(listing.PublicUrl));
            await OnNavigated.InvokeAsync(location);
            await DispatchAsync(Constants.DomEvents.Navigated, JsonSerializer.Serialize(
                location, FileManagerEventJsonContext.Default.FileLocation));
        }

        if (isInfoOpen)
        {
            await LoadDetailAsync();
        }

        await RememberPlaceAsync();
    }

    /// <summary>The host named a root or a folder, so this instance stays where it was put.</summary>
    private bool HostPlaced => !string.IsNullOrWhiteSpace(Root) || !string.IsNullOrWhiteSpace(Path);

    private bool placeLoaded;

    private async Task RestoreRememberedAsync()
    {
        if (HostPlaced)
        {
            placeLoaded = true;
            return;
        }

        await ApplyRememberedSortAsync();
        (string RootId, string Path)? remembered = await ReadRememberedPlaceAsync();
        placeLoaded = true;

        if (remembered is { } place
            && rootId is not null
            && (!place.RootId.Equals(rootId, StringComparison.OrdinalIgnoreCase)
                || !place.Path.Equals(CurrentPath, StringComparison.OrdinalIgnoreCase)))
        {
            await OpenAsync(place.RootId, place.Path, notify: false);
            if (rootId is not null && listing is not null)
            {
                navigation.Reset(new History.BrowsePlace(rootId, listing.Path));
            }

            return;
        }

        if (sortBy != ListingSortField.Name || descending)
        {
            await RefreshViewAsync();
        }
    }

    private async Task ApplyRememberedSortAsync()
    {
        if (HostPlaced || await interop.GetStoredAsync("sort") is not { Length: > 0 } stored)
        {
            return;
        }

        if (TryReadSort(stored, out ListingSortField field, out bool storedDescending))
        {
            sortBy = field;
            descending = storedDescending;
        }
    }

    private async Task<(string RootId, string Path)?> ReadRememberedPlaceAsync()
    {
        if (HostPlaced || await interop.GetStoredAsync("place") is not { Length: > 0 } stored)
        {
            return null;
        }

        int split = stored.IndexOf('\n');
        if (split <= 0 || split == stored.Length - 1)
        {
            return null;
        }

        string id = stored[..split];
        string? known = roots.FirstOrDefault(root => root.Id.Equals(id, StringComparison.OrdinalIgnoreCase))?.Id;
        if (known is null)
        {
            return null;
        }

        return (known, VirtualPath.Normalize(stored[(split + 1)..]));
    }

    private async Task RememberPlaceAsync()
    {
        if (!placeLoaded || HostPlaced || rootId is null || listing is null)
        {
            return;
        }

        await interop.SetStoredAsync("place", rootId + "\n" + listing.Path);
    }

    private static bool TryReadSort(string stored, out ListingSortField field, out bool storedDescending)
    {
        storedDescending = stored.EndsWith(":desc", StringComparison.OrdinalIgnoreCase);
        string name = stored;
        if (storedDescending || stored.EndsWith(":asc", StringComparison.OrdinalIgnoreCase))
        {
            name = stored[..stored.LastIndexOf(':')];
        }

        return Enum.TryParse(name, ignoreCase: true, out field);
    }

    private Task LoadAsync() => LoadAsync(CurrentPath);

    private async Task LoadAsync(string path)
    {
        if (rootId is null)
        {
            return;
        }

        var result = await Service.ListAsync(new ListingRequest(
            rootId,
            path,
            string.IsNullOrWhiteSpace(filter) ? null : filter,
            kindFilter,
            sortBy,
            descending,
            showHidden,
            1,
            pageSize));

        if (result.IsSuccess)
        {
            listing = result.Value;
            loadError = null;

            // A folder listing must not drop a selection made in search results.
            if (!ShowingSearch)
            {
                selection.IntersectWith(listing.Items.Select(i => i.Path));
            }
            return;
        }

        if (listing is null || result.Status != ResultStatus.NotFound || path.Equals(Floor, StringComparison.OrdinalIgnoreCase))
        {
            listing = null;
            loadError = result.GetDisplayMessage();
            return;
        }

        // The folder vanished underneath us; fall back to its nearest parent, not above the floor.
        string fallback = VirtualPath.GetParent(path) ?? Floor;
        if (!IsWithinBase(fallback) || fallback.Equals(path, StringComparison.OrdinalIgnoreCase))
        {
            listing = null;
            loadError = result.GetDisplayMessage();
            return;
        }

        toasts.Error(result.GetDisplayMessage());
        await LoadAsync(fallback);
    }

    private async Task GoUpAsync()
    {
        if (rootId is not null && VirtualPath.GetParent(CurrentPath) is { } parent && IsWithinBase(parent))
        {
            await NavigateAsync(rootId, parent);
        }
    }

    private async Task LoadMoreAsync()
    {
        pageSize += 500;
        await LoadAsync();
    }

    private async Task OnFilterChangedAsync()
    {
        if (searchScope == SearchScope.Folder)
        {
            await LoadAsync();
            return;
        }

        await RunSearchAsync();
    }

    private async Task OnScopeChangedAsync(ChangeEventArgs change)
    {
        if (Enum.TryParse(change.Value?.ToString(), out SearchScope scope))
        {
            await SetSearchScopeAsync(scope);
        }
    }

    private async Task SetSearchScopeAsync(SearchScope scope)
    {
        searchScope = scope;
        searchResults = null;
        searchError = null;
        searchVersion++;
        selection.Clear();
        rangeAnchor = null;
        activeKey = null;

        if (scope == SearchScope.Folder || string.IsNullOrWhiteSpace(filter))
        {
            await LoadAsync();
            return;
        }

        await RunSearchAsync();
    }

    private async Task RunSearchAsync()
    {
        int version = ++searchVersion;
        string query = filter.Trim();
        if (query.Length == 0)
        {
            searchResults = null;
            searchError = null;
            return;
        }

        var result = await Service.SearchAsync(new SearchRequest(
            query,
            IsConfined || searchScope != SearchScope.All ? rootId : null,
            IsConfined ? Floor : null,
            kindFilter,
            showHidden,
            sortBy,
            descending));

        if (version != searchVersion)
        {
            return;
        }

        if (result.IsSuccess)
        {
            searchResults = result.Value;
            searchError = null;
            selection.IntersectWith(Rows().Select(row => row.Key));
            return;
        }

        searchResults = null;
        searchError = result.GetDisplayMessage();
    }

    private async Task ClearSearchAsync()
    {
        await LeaveSearchAsync();
        selection.Clear();
        rangeAnchor = null;
        activeKey = null;
        await LoadAsync();
    }

    private async Task LeaveSearchAsync()
    {
        filter = string.Empty;
        searchScope = SearchScope.Folder;
        searchResults = null;
        searchError = null;
        searchVersion++;
        await Task.CompletedTask;
    }

    private Task RefreshViewAsync() => ShowingSearch ? RunSearchAsync() : LoadAsync();

    private async Task SetKindFilterAsync(KindFilter value)
    {
        kindFilter = value;
        await RefreshViewAsync();
    }

    private async Task SortByAsync(ListingSortField field)
    {
        // Choosing the active field again flips direction, which is what a column header implies.
        descending = sortBy == field && !descending;
        sortBy = field;
        if (!HostPlaced)
        {
            await interop.SetStoredAsync("sort", descending ? $"{sortBy}:desc" : sortBy.ToString());
        }

        await RefreshViewAsync();
    }

    private async Task ToggleHiddenAsync()
    {
        showHidden = !showHidden;
        await RefreshViewAsync();
    }

    private async Task SetViewModeAsync(ListingViewMode mode)
    {
        viewMode = mode;
        await interop.SetStoredAsync("view", mode.ToString());
    }

    private async Task ToggleInfoAsync()
    {
        isInfoOpen = !isInfoOpen;
        if (isInfoOpen)
        {
            isLanguageOpen = false;
        }

        await LoadDetailAsync();
    }

    private void ToggleMenu(string name) => openMenu = openMenu == name ? null : name;

    private async Task RunMenuAsync(Func<Task> action)
    {
        openMenu = null;
        await action();
    }

    // ------------------------------------------------------------------- selection

    private bool IsSelectable(FileSystemItemDto item) =>
        !IsPicker || (!item.IsDirectory && FileKinds.IsAccepted(item.Name, Accept));

    private async Task OnItemClickAsync((ListingEntry Entry, MouseEventArgs Args) e)
    {
        var (entry, args) = e;
        contextMenu = null;
        activeKey = entry.Key;

        if (args.ShiftKey && rangeAnchor is not null && SelectionMode != Constants.SelectionModes.Single)
        {
            SelectRange(rangeAnchor, entry.Key);
        }
        else if ((args.CtrlKey || args.MetaKey) && SelectionMode != Constants.SelectionModes.Single)
        {
            if (!selection.Remove(entry.Key))
            {
                selection.Add(entry.Key);
            }

            rangeAnchor = entry.Key;
        }
        else
        {
            selection.Clear();
            selection.Add(entry.Key);
            rangeAnchor = entry.Key;
        }

        await LoadDetailAsync();
    }

    private void SelectRange(string from, string to)
    {
        var rows = Rows();
        int start = rows.FindIndex(row => row.Key == from);
        int end = rows.FindIndex(row => row.Key == to);
        if (start < 0 || end < 0)
        {
            return;
        }

        selection.Clear();
        int first = Math.Min(start, end);
        int last = Math.Max(start, end);
        for (int index = first; index <= last; index++)
        {
            var row = rows[index];
            if (IsPicker && !IsSelectable(row.Item))
            {
                continue;
            }

            selection.Add(row.Key);
        }
    }

    private async Task ToggleSelectAsync((ListingEntry Entry, MouseEventArgs Args) e)
    {
        activeKey = e.Entry.Key;
        if (e.Args.ShiftKey && rangeAnchor is not null && SelectionMode != Constants.SelectionModes.Single)
        {
            SelectRange(rangeAnchor, e.Entry.Key);
        }
        else if (!selection.Remove(e.Entry.Key) && (!IsPicker || IsSelectable(e.Entry.Item)))
        {
            selection.Add(e.Entry.Key);
            rangeAnchor = e.Entry.Key;
        }
        else
        {
            rangeAnchor = e.Entry.Key;
        }

        await LoadDetailAsync();
    }

    private async Task SelectAllAsync(bool select)
    {
        if (select && !ShowingSearch && listing is { } current && current.TotalCount > current.Items.Count
            && SelectionMode != Constants.SelectionModes.Single)
        {
            pageSize = Math.Min(current.TotalCount, 10_000);
            await LoadAsync();
        }

        selection.Clear();
        if (select && SelectionMode != Constants.SelectionModes.Single)
        {
            foreach (var row in Rows())
            {
                if (!IsPicker || IsSelectable(row.Item))
                {
                    selection.Add(row.Key);
                }
            }

            if (Rows() is { Count: > 0 } rows)
            {
                rangeAnchor ??= rows[0].Key;
                activeKey ??= rows[0].Key;
            }
        }

        await LoadDetailAsync();
    }

    private async Task InvertSelectionAsync()
    {
        if (SelectionMode == Constants.SelectionModes.Single)
        {
            return;
        }

        if (!ShowingSearch && listing is { } current && current.TotalCount > current.Items.Count)
        {
            pageSize = Math.Min(current.TotalCount, 10_000);
            await LoadAsync();
        }

        var next = new HashSet<string>(StringComparer.Ordinal);
        foreach (ListingEntry row in Rows())
        {
            if ((!IsPicker || IsSelectable(row.Item)) && !selection.Contains(row.Key))
            {
                next.Add(row.Key);
            }
        }

        selection.Clear();
        selection.UnionWith(next);
        if (Rows() is { Count: > 0 } rows)
        {
            rangeAnchor ??= rows[0].Key;
            activeKey ??= rows[0].Key;
        }

        await LoadDetailAsync();
    }

    private void ClearSelection(MouseEventArgs args)
    {
        // A right-click opens the background menu, which can invert the selection. Only a primary
        // click on the empty listing drops what is selected. Item clicks stop propagation.
        if (args.Button != 0)
        {
            return;
        }

        selection.Clear();
        rangeAnchor = null;
        activeKey = null;
        detail = null;
        contextMenu = null;
    }

    private async Task LoadDetailAsync()
    {
        var rows = SelectedRows();
        if (!isInfoOpen || rows.Count > 1)
        {
            detail = null;
            if (isInfoOpen && rows.Count > 1)
            {
                await MeasureSelectionAsync(rows);
            }
            else
            {
                selectionSize = null;
                selectionSizePending = false;
                selectionIncludesFolders = false;
            }

            return;
        }

        selectionSize = null;
        selectionSizePending = false;
        selectionIncludesFolders = false;

        if (rows.Count == 1)
        {
            var result = await Service.GetDetailAsync(rows[0].RootId, rows[0].Item.Path);
            detail = result.IsSuccess ? result.Value : null;
            return;
        }

        if (rootId is null || listing is null)
        {
            detail = null;
            return;
        }

        string path = listing.Path;
        var folder = await Service.GetDetailAsync(rootId, path);
        detail = folder.IsSuccess ? folder.Value : null;
    }

    /// <summary>
    /// Adds up the selection. File sizes are already known. Each selected folder is measured,
    /// including the files inside it, so a mixed selection is not just the loose files.
    /// </summary>
    private async Task MeasureSelectionAsync(IReadOnlyList<ListingEntry> rows)
    {
        int version = ++selectionSizeVersion;
        selectionIncludesFolders = rows.Any(row => row.Item.IsDirectory);
        selectionFileCount = rows.Count(row => !row.Item.IsDirectory);
        selectionSize = rows.Where(row => !row.Item.IsDirectory).Sum(row => row.Item.SizeBytes);
        selectionSizePending = selectionIncludesFolders;
        if (!selectionIncludesFolders)
        {
            return;
        }

        StateHasChanged();
        long bytes = selectionSize.Value;

        foreach (ListingEntry folder in rows.Where(row => row.Item.IsDirectory))
        {
            var size = await Service.GetDirectorySizeAsync(folder.RootId, folder.Item.Path);
            if (version != selectionSizeVersion)
            {
                return;
            }

            if (!size.IsSuccess)
            {
                continue;
            }

            bytes += size.Value.SizeBytes;
            selectionFileCount += size.Value.FileCount;
            selectionSize = bytes;
            StateHasChanged();
        }

        if (version == selectionSizeVersion)
        {
            selectionSizePending = false;
        }
    }

    // -------------------------------------------------------------------- permissions

    private FilePermission Clamp(FilePermission permissions) =>
        ReadOnly ? permissions & FilePermissionExtensions.NonMutating : permissions;

    /// <summary>Whether the caller holds every flag in <paramref name="permission"/> on the current folder.</summary>
    private bool Can(FilePermission permission) =>
        listing is not null && Clamp(listing.Permissions).Has(permission);

    private bool CanOnSelection(FilePermission permission) =>
        SelectedItems is { Count: > 0 } items && items.All(i => Clamp(i.Permissions).Has(permission));

    private bool CanOn(FileSystemItemDto item, FilePermission permission) => Clamp(item.Permissions).Has(permission);

    private bool CanDrag(FileSystemItemDto item) => CanOn(item, FilePermission.Read);

    // ----------------------------------------------------------------------- opening

    private async Task ActivateAsync(ListingEntry entry)
    {
        var item = entry.Item;
        if (item.IsDirectory)
        {
            await NavigateAsync(entry.RootId, item.Path);
            return;
        }

        if (IsPicker)
        {
            if (IsSelectable(item))
            {
                selection.Clear();
                selection.Add(entry.Key);
                activeKey = entry.Key;
                await ConfirmSelectionAsync();
            }

            return;
        }

        await OpenFileAsync(entry.RootId, item);
    }

    private async Task OpenFileAsync(string itemRoot, FileSystemItemDto item)
    {
        // An image opens in the preview. A plugged-in editor such as FileRobot stays on the
        // toolbar and the context menu, so opening a picture does not drop the user into it.
        if (item.Kind == FileKind.Image && CanOn(item, FilePermission.Read))
        {
            ShowPreview(itemRoot, item);
            return;
        }

        if (CanOn(item, FilePermission.Modify))
        {
            var editors = await EditorsForAsync(item);
            if (editors.Count > 0)
            {
                await OpenExternalEditorAsync(itemRoot, item, editors[0]);
                return;
            }
        }

        if (FileKinds.IsEditable(item.Kind) && CanOn(item, FilePermission.Read))
        {
            await EditAsync(item, itemRoot);
        }
        else if (FileKinds.CanPreview(item.Kind) && CanOn(item, FilePermission.Read))
        {
            ShowPreview(itemRoot, item);
        }
        else if (CanOn(item, FilePermission.Download))
        {
            await DownloadAsync(itemRoot, [item]);
        }
    }

    private bool CanPreviewSelection =>
        SelectedRows() is [var only]
        && !only.Item.IsDirectory
        && FileKinds.CanPreview(only.Item.Kind)
        && CanOn(only.Item, FilePermission.Read);

    private bool CanEditSelection =>
        SelectedRows() is [var only]
        && !only.Item.IsDirectory
        && (HasExternalEditor(only) || (FileKinds.IsEditable(only.Item.Kind) && CanOn(only.Item, FilePermission.Read)));

    private bool HasExternalEditor(ListingEntry entry) =>
        editorsSelectionKey == entry.Key && matchedEditors.Count > 0 && CanOn(entry.Item, FilePermission.Modify);

    private string EditButtonTitle =>
        SelectedRows() is [var only] && HasExternalEditor(only)
            ? Text.Format("Menu.EditWith", matchedEditors[0].Name)
            : SelectedRows() is [var file] && FileKinds.IsEditable(file.Item.Kind) && !CanOn(file.Item, FilePermission.Modify)
                ? Text["Menu.ViewSource"]
                : Text["Menu.Edit"];

    private string EditButtonIcon =>
        SelectedRows() is [var only] && FileKinds.IsEditable(only.Item.Kind) && !HasExternalEditor(only) && !CanOn(only.Item, FilePermission.Modify)
            ? "file-code"
            : "pencil";

    private Task PreviewSelectionAsync()
    {
        if (SelectedRows() is not [var only])
        {
            return Task.CompletedTask;
        }

        ShowPreview(only.RootId, only.Item);
        return Task.CompletedTask;
    }

    private async Task EditSelectionAsync()
    {
        if (SelectedRows() is not [var only])
        {
            return;
        }

        if (HasExternalEditor(only))
        {
            await OpenExternalEditorAsync(only.RootId, only.Item, matchedEditors[0]);
            return;
        }

        if (FileKinds.IsEditable(only.Item.Kind))
        {
            await EditAsync(only.Item, only.RootId);
        }
    }

    private void ShowPreview(string itemRoot, FileSystemItemDto item)
    {
        previewItem = item;
        previewRoot = itemRoot;
    }

    /// <summary>
    /// Remembers which plugged-in editors claim the selected file. The toolbar reads that on the
    /// next render. The key is stored before the interop call, so a selection change during the
    /// call does not apply the answer to a different file.
    /// </summary>
    private async Task RefreshMatchedEditorsAsync()
    {
        if (!isAttached)
        {
            return;
        }

        FileSystemItemDto? item = null;
        string? key = null;
        if (SelectedRows() is [var only] && !only.Item.IsDirectory)
        {
            item = only.Item;
            key = only.Key;
        }

        if (key == editorsSelectionKey)
        {
            return;
        }

        editorsSelectionKey = key;
        var editors = item is null ? [] : await EditorsForAsync(item);
        if (editorsSelectionKey != key)
        {
            return;
        }

        matchedEditors = editors;
        StateHasChanged();
    }

    private async Task EditAsync(FileSystemItemDto item, string? itemRoot = null)
    {
        string target = itemRoot ?? ActionRootId ?? rootId ?? string.Empty;
        if (editor is not null && target.Length > 0)
        {
            await editor.OpenAsync(target, item.Path);
        }
    }

    private async Task ClosePreviewAsync()
    {
        previewItem = null;
        await interop.FocusAsync(rootElement);
    }

    private Task<bool> ConfirmDiscardAsync() =>
        confirm?.ShowAsync(Text["Confirm.Discard.Title"], Text["Confirm.Discard.Message"], Text["Dialog.Discard"], isDestructive: true)
        ?? Task.FromResult(true);

    // ------------------------------------------------------------------- picker

    private async Task ConfirmSelectionAsync()
    {
        if (!CanConfirmSelection || rootId is null)
        {
            return;
        }

        var files = SelectedRows()
            .Select(row => new SelectedFile(
                row.RootId,
                row.Item.Path,
                row.Item.Name,
                row.Item.SizeBytes,
                FileKinds.GetMimeType(row.Item.Name),
                urls.Download(row.RootId, row.Item.Path),
                urls.Public(row.Item.PublicUrl)))
            .ToList();

        await OnSelected.InvokeAsync(files);
        await DispatchAsync(Constants.DomEvents.Selected, JsonSerializer.Serialize(
            new FileSelection(files), FileManagerEventJsonContext.Default.FileSelection));
    }

    private async Task DispatchAsync(string eventName, string detailJson)
    {
        if (isAttached)
        {
            await interop.DispatchAsync(rootElement, eventName, detailJson);
        }
    }

    /// <summary>
    /// Applies <see cref="Kind"/> when the host changes it. Returns whether a listing already on
    /// screen has to be loaded again. The first open loads through <see cref="OpenAsync"/>.
    /// </summary>
    private bool UpdateKind()
    {
        if (string.Equals(appliedKind, Kind, StringComparison.Ordinal))
        {
            return false;
        }

        appliedKind = Kind;
        if (string.IsNullOrWhiteSpace(Kind) || !TryParseKind(Kind, out var parsed))
        {
            kindLocked = false;
            return false;
        }

        kindLocked = true;
        bool changed = kindFilter != parsed;
        kindFilter = parsed;
        return changed && appliedParameters is not null;
    }

    private static bool TryParseKind(string value, out KindFilter filter)
    {
        if (value.Equals("folder", StringComparison.OrdinalIgnoreCase))
        {
            filter = KindFilter.Folders;
            return true;
        }

        return Enum.TryParse(value, ignoreCase: true, out filter);
    }

    private static ListingViewMode ParseView(string? value) =>
        Enum.TryParse(value, ignoreCase: true, out ListingViewMode mode) ? mode : ListingViewMode.Tiles;

    private List<ListingEntry> Rows()
    {
        if (ShowingSearch && searchResults is not null)
        {
            return searchResults.Hits.Select(hit => new ListingEntry(KeyFor(hit.RootId, hit.Path), hit.RootId, ToItem(hit), hit.Location)).ToList();
        }

        if (listing is null || rootId is null)
        {
            return [];
        }

        return listing.Items.Select(item => new ListingEntry(item.Path, rootId, item)).ToList();
    }

    private string SelectionKey(string itemRoot, string path) => ShowingSearch ? KeyFor(itemRoot, path) : path;

    private static string KeyFor(string itemRoot, string path) => itemRoot + "|" + path;

    private static FileSystemItemDto ToItem(SearchHitDto hit) => new(
        hit.Name,
        hit.Path,
        hit.IsDirectory,
        hit.SizeBytes,
        hit.ModifiedAt,
        hit.Kind,
        hit.Extension,
        hit.IsHidden,
        hit.Permissions,
        hit.HasThumbnail,
        hit.PublicUrl);

    private async Task MoveSelectionAsync(string combo)
    {
        var rows = Rows();
        if (rows.Count == 0)
        {
            return;
        }

        bool extend = combo.StartsWith("shift+", StringComparison.Ordinal) && SelectionMode != Constants.SelectionModes.Single;
        bool moveOnly = combo.StartsWith("ctrl+", StringComparison.Ordinal);
        string key = combo[(combo.LastIndexOf('+') + 1)..];
        int current = activeKey is null ? -1 : rows.FindIndex(row => row.Key == activeKey);
        int next = key switch
        {
            "Home" => 0,
            "End" => rows.Count - 1,
            "ArrowUp" or "ArrowLeft" => current < 0 ? 0 : Math.Max(0, current - 1),
            "ArrowDown" or "ArrowRight" => current < 0 ? 0 : Math.Min(rows.Count - 1, current + 1),
            _ => current,
        };

        if (next < 0)
        {
            return;
        }

        var target = rows[next];
        activeKey = target.Key;
        if (moveOnly)
        {
            await FocusActiveAsync();
            return;
        }

        if (extend && rangeAnchor is not null)
        {
            SelectRange(rangeAnchor, target.Key);
        }
        else
        {
            selection.Clear();
            if (!IsPicker || IsSelectable(target.Item) || target.Item.IsDirectory)
            {
                selection.Add(target.Key);
            }

            rangeAnchor = target.Key;
        }

        await LoadDetailAsync();
        await FocusActiveAsync();
    }

    private async Task ToggleActiveAsync(bool extend)
    {
        var rows = Rows();
        var active = rows.FirstOrDefault(row => row.Key == activeKey);
        if (active is null || SelectionMode == Constants.SelectionModes.Single)
        {
            return;
        }

        if (extend && rangeAnchor is not null)
        {
            SelectRange(rangeAnchor, active.Key);
        }
        else if (!selection.Remove(active.Key) && (!IsPicker || IsSelectable(active.Item)))
        {
            selection.Add(active.Key);
            rangeAnchor = active.Key;
        }

        await LoadDetailAsync();
    }

    private async Task FocusActiveAsync()
    {
        if (isAttached && activeKey is not null)
        {
            await interop.FocusItemAsync(listingElement, activeKey);
        }
    }

    private sealed record Clipboard(string RootId, HashSet<string> Paths, bool IsCut);

    /// <summary>
    /// Releases the resources used by this instance.
    /// </summary>
    /// <returns>A task that represents the asynchronous operation.</returns>
    public async ValueTask DisposeAsync()
    {
        try
        {
            // Prerendering disposes the component without ever attaching; only detach what an
            // interactive render installed.
            if (isAttached)
            {
                if (callbackReference is not null)
                {
                    await interop.CloseEditorAsync(callbackReference);
                }

                await interop.DetachAsync(rootElement);
            }

            await interop.DisposeAsync();
        }
        catch (Exception ex) when (ex is JSDisconnectedException or InvalidOperationException or ObjectDisposedException or TaskCanceledException)
        {
            // The circuit or page is already gone.
        }

        callbackReference?.Dispose();
        toasts.Dispose();
    }
}