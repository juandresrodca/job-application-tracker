using JobTracker.Application.Interfaces;
using JobTracker.Application.Services;
using JobTracker.Domain.Interfaces;

namespace JobTracker.WPF.ViewModels;

public class DiscoverViewModel : ViewModelBase
{
    private readonly MarketScanService _market;
    private readonly ISkillRepository _skillRepo;
    private readonly IMatchScoreService _matchScore;
    private readonly IJobApplicationService _applications;
    private readonly ISettingsService _settings;
    private CancellationTokenSource? _scan;
    private IReadOnlyList<MarketListing> _listings = [];
    private Dictionary<string, int> _tracked = new();

    public DiscoverViewModel(MarketScanService market, ISkillRepository skillRepo,
        IMatchScoreService matchScore, IJobApplicationService applications, ISettingsService settings)
    {
        _market = market;
        _skillRepo = skillRepo;
        _matchScore = matchScore;
        _applications = applications;
        _settings = settings;
        _boards = settings.MarketBoards ?? "stripe, monzo, gitlab";
        ScanCommand = new AsyncRelayCommand(ScanAsync, () => !string.IsNullOrWhiteSpace(Boards));
        SwitchModeCommand = new RelayCommand(() => IsBrowserMode = !IsBrowserMode, () => !IsBusy);
        CancelCommand = new RelayCommand(CancelScan);
        ClearCommand = new RelayCommand(() =>
        {
            Keyword = Location = string.Empty;
            RemoteOnly = HideTracked = NewestFirst = false;
        });
    }

    public event Action<DiscoveredJobVm>? TrackRequested;
    public AsyncRelayCommand ScanCommand { get; }
    public RelayCommand SwitchModeCommand { get; }
    public RelayCommand CancelCommand { get; }
    public RelayCommand ClearCommand { get; }

    private string _boards;
    public string Boards { get => _boards; set => SetField(ref _boards, value); }

    private bool _isBusy;
    public bool IsBusy { get => _isBusy; private set => SetField(ref _isBusy, value); }

    private string _statusMessage = "Only board names are sent to Greenhouse. Your filters and skills stay on this device.";
    public string StatusMessage { get => _statusMessage; set => SetField(ref _statusMessage, value); }

    private bool _hasScanned;
    private string _keyword = string.Empty;
    public string Keyword { get => _keyword; set { if (SetField(ref _keyword, value)) Filter(); } }
    private string _location = string.Empty;
    public string Location { get => _location; set { if (SetField(ref _location, value)) Filter(); } }
    private bool _remoteOnly;
    public bool RemoteOnly { get => _remoteOnly; set { if (SetField(ref _remoteOnly, value)) Filter(); } }
    private bool _hideTracked;
    public bool HideTracked { get => _hideTracked; set { if (SetField(ref _hideTracked, value)) Filter(); } }
    private bool _newestFirst;
    public bool NewestFirst { get => _newestFirst; set { if (SetField(ref _newestFirst, value)) Filter(); } }

    public IReadOnlyList<DiscoveredJobVm> Results { get; private set; } = [];
    public string CountText => $"{Results.Count:N0} of {_listings.Count:N0} roles";
    public string SkillTrends { get; private set; } = string.Empty;
    public bool HasListings => _listings.Count > 0;
    public string EmptyTitle => IsBusy ? "Scanning boards…" : HasListings ? "No matching roles"
        : _hasScanned ? "No openings on these boards" : "Find your next role";
    public string EmptyHint => IsBusy ? "Comparing public postings with your skill catalog."
        : HasListings ? "Clear filters or try a broader keyword."
        : _hasScanned ? "Try other Greenhouse boards or browse job sites."
        : "Scan public Greenhouse boards to compare openings and see which skills come up most.";

    public void CancelScan() => _scan?.Cancel();

    public async Task ScanAsync()
    {
        if (IsBusy) return;
        using var source = new CancellationTokenSource();
        _scan = source;
        var input = Boards;
        var ct = source.Token;
        IsBusy = true;
        NotifyEmptyState();
        StatusMessage = "Checking public job boards…";
        try
        {
            var skills = (await _skillRepo.GetAllAsync()).Select(s => s.Name).ToArray();
            await RefreshTrackedAsync();
            var scan = await Task.Run(() => _market.ScanAsync(input, skills, ct), ct);
            ct.ThrowIfCancellationRequested();

            var success = scan.BoardCount - scan.FailedBoards.Count;
            var failures = scan.FailedBoards.Count == 0 ? "" : $"  ·  Unavailable boards: {string.Join(", ", scan.FailedBoards)}";
            if (success == 0)
            {
                StatusMessage = "Check your connection and board names." + failures + PreviousResultsHint;
                return;
            }

            _hasScanned = true;
            _listings = scan.Listings;
            Filter();
            StatusMessage = $"{_listings.Count:N0} openings across {success} of {scan.BoardCount} boards  ·  {DateTime.Now:HH:mm}" + failures;
            _settings.MarketBoards = input;
            try { _settings.Save(); }
            catch (Exception ex) { StatusMessage += $"  ·  Could not save board list: {ex.Message}"; }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            StatusMessage = "Scan cancelled." + PreviousResultsHint;
        }
        catch (Exception ex)
        {
            StatusMessage = ex.Message + PreviousResultsHint;
        }
        finally
        {
            _scan = null;
            IsBusy = false;
            NotifyEmptyState();
        }
    }

    private string PreviousResultsHint => HasListings ? " Showing previous results." : "";

    public async Task RefreshTrackedAsync()
    {
        var apps = await _applications.GetAllApplicationsAsync();
        _tracked = apps.Select(a => (Key: MarketScanService.PostingKey(a.JobPostingUrl), a.Id))
            .Where(a => a.Key != null).DistinctBy(a => a.Key).ToDictionary(a => a.Key!, a => a.Id);
        Filter();
    }

    private int? TrackedId(string url) =>
        MarketScanService.PostingKey(url) is { } key && _tracked.TryGetValue(key, out var id) ? id : null;

    private void Filter()
    {
        var term = Keyword.Trim();
        var place = Location.Trim();
        var jobs = _listings.Where(l =>
                (!RemoteOnly || l.Remote) &&
                (place.Length == 0 || l.Job.Location?.Contains(place, StringComparison.OrdinalIgnoreCase) == true) &&
                (l.Job.Title.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                 l.Company.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                 l.Skills.Any(s => s.Contains(term, StringComparison.OrdinalIgnoreCase))))
            .Select(l => new DiscoveredJobVm(l, TrackedId(l.Job.Url)))
            .Where(vm => !HideTracked || vm.TrackedId == null);
        var sorted = NewestFirst
            ? jobs.OrderByDescending(j => j.Dto.UpdatedAt).ThenByDescending(j => j.Listing.Skills.Count)
            : jobs.OrderByDescending(j => j.Listing.Skills.Count).ThenByDescending(j => j.Dto.UpdatedAt);
        Results = sorted.ThenBy(j => j.Title).ToArray();
        SkillTrends = string.Join("     ·     ", Results.SelectMany(j => j.Listing.Skills)
            .GroupBy(s => s, StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(g => g.Count()).ThenBy(g => g.Key)
            .Take(5).Select(g => $"{g.Key}  {g.Count()}"));
        if (SkillTrends.Length == 0) SkillTrends = "No catalog skills found in these roles";
        OnPropertyChanged(nameof(Results));
        OnPropertyChanged(nameof(CountText));
        OnPropertyChanged(nameof(SkillTrends));
        OnPropertyChanged(nameof(HasListings));
        NotifyEmptyState();
    }

    private void NotifyEmptyState()
    {
        OnPropertyChanged(nameof(EmptyTitle));
        OnPropertyChanged(nameof(EmptyHint));
    }

    // Embedded browser
    private bool _isBrowserMode;
    public bool IsBrowserMode
    {
        get => _isBrowserMode;
        set { SetField(ref _isBrowserMode, value); OnPropertyChanged(nameof(IsBoardsMode)); }
    }
    public bool IsBoardsMode => !IsBrowserMode;

    public record SitePreset(string Name, string Url)
    {
        public override string ToString() => Name;
    }

    public IReadOnlyList<SitePreset> SitePresets { get; } = new[]
    {
        new SitePreset("Indeed (IE)", "https://ie.indeed.com/"),
        new SitePreset("IrishJobs", "https://www.irishjobs.ie/"),
        new SitePreset("Jobs.ie", "https://www.jobs.ie/"),
        new SitePreset("LinkedIn Jobs", "https://www.linkedin.com/jobs/"),
    };

    private SitePreset? _selectedSite;
    public SitePreset? SelectedSite
    {
        get => _selectedSite;
        set
        {
            SetField(ref _selectedSite, value);
            if (value is not null) { CurrentUrl = value.Url; NavigateRequested?.Invoke(value.Url); }
        }
    }

    private string _currentUrl = string.Empty;
    public string CurrentUrl { get => _currentUrl; set => SetField(ref _currentUrl, value); }

    /// <summary>The view hosts the WebView2 control; it navigates when this fires.</summary>
    public event Action<string>? NavigateRequested;

    public void RequestNavigate() => NavigateRequested?.Invoke(CurrentUrl);

    // ── Scanned page state ───────────────────────────────────────────────────
    private string? _scannedTitle;
    public string? ScannedTitle { get => _scannedTitle; private set => SetField(ref _scannedTitle, value); }

    private string? _scannedCompany;
    public string? ScannedCompany { get => _scannedCompany; private set => SetField(ref _scannedCompany, value); }

    private string? _scannedDescription;
    private string? _scannedUrl;

    private bool _hasScan;
    public bool HasScan { get => _hasScan; private set => SetField(ref _hasScan, value); }

    private string _scanMatchText = string.Empty;
    public string ScanMatchText { get => _scanMatchText; private set => SetField(ref _scanMatchText, value); }

    /// <summary>Skills mentioned on the scanned page — used for in-page highlighting.</summary>
    public IReadOnlyList<string> ScannedSkills { get; private set; } = Array.Empty<string>();

    private string _browserStatus = "Pick a job site, open a job posting, then press Scan page.";
    public string BrowserStatus { get => _browserStatus; set => SetField(ref _browserStatus, value); }

    private int _pageVersion;
    public void ClearPageScan()
    {
        _pageVersion++;
        HasScan = false;
        ScannedSkills = [];
        BrowserStatus = "Open a posting and choose Scan page.";
    }

    public async Task ApplyScanAsync(string? title, string? company, string? description, string url)
    {
        var version = _pageVersion;
        _scannedDescription = description;
        _scannedUrl = url;
        ScannedTitle = string.IsNullOrWhiteSpace(title) ? "(no title detected)" : title.Trim();
        ScannedCompany = string.IsNullOrWhiteSpace(company) ? null : company.Trim();

        var skills = (await _skillRepo.GetAllAsync())
            .Select(s => new SkillMatchInput(s.Name, Selected: true))
            .ToList();
        if (version != _pageVersion) return;
        var match = _matchScore.Compute(description, skills);

        ScannedSkills = match.MatchedSkills;
        ScanMatchText = match.HasDetections
            ? $"{match.MatchedSkills.Count} of your skills mentioned: {string.Join(", ", match.MatchedSkills)}"
            : "No catalog skills detected in this posting.";

        HasScan = true;
        BrowserStatus = "Scanned. Highlight your skills on the page, or track this job.";
    }

    public void TrackScanned()
    {
        if (!HasScan) return;
        var dto = new DiscoveredJobDto(0, ScannedTitle ?? "Unknown role", null,
            _scannedUrl ?? CurrentUrl, _scannedDescription, null);
        TrackRequested?.Invoke(new DiscoveredJobVm(new MarketListing(dto, ScannedCompany ?? "", ScannedSkills), TrackedId(dto.Url)));
    }

    public void RequestTrack(DiscoveredJobVm job) => TrackRequested?.Invoke(job);
}

public record DiscoveredJobVm(MarketListing Listing, int? TrackedId)
{
    public DiscoveredJobDto Dto => Listing.Job;
    public string Title => Dto.Title;
    public string Url => Dto.Url;
    public string Company => Listing.Company;
    public string Details => $"{Company}  ·  {Dto.Location ?? "Location unspecified"}" +
        (Dto.UpdatedAt is { } date ? $"  ·  Updated {date:dd MMM yyyy}" : "");
    public string TrackLabel => TrackedId.HasValue ? "View application" : "Track";
    public string RelevanceText => Listing.Skills.Count == 0 ? "No catalog skills mentioned"
        : $"{Listing.Skills.Count} {(Listing.Skills.Count == 1 ? "skill" : "skills")} mentioned  ·  {string.Join(", ", Listing.Skills)}";
}
