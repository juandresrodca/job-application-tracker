using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows;
using JobTracker.Application.DTOs;
using JobTracker.Application.Interfaces;
using JobTracker.Domain.Enums;
using JobTracker.WPF.Interfaces;
using JobTracker.WPF.Services;

namespace JobTracker.WPF.ViewModels;

public class DashboardViewModel : ViewModelBase, IRefreshable
{
    private readonly IJobApplicationService _appService;
    private readonly IInterviewService _interviewService;
    private readonly IDialogService _dialog;

    // ── Observable collections ──────────────────────────────────────────────
    public ObservableCollection<JobApplicationDto> Applications { get; } = new();
    public ObservableCollection<JobApplicationDto> FilteredApplications { get; } = new();
    public ObservableCollection<KanbanColumnVm> KanbanColumns { get; } = new();
    public ObservableCollection<InterviewDto> UpcomingInterviews { get; } = new();

    public bool HasUpcomingInterviews => UpcomingInterviews.Count > 0;

    // ── Filter / sort state ─────────────────────────────────────────────────
    private string _statusFilter = "All stages";
    public string StatusFilter
    {
        get => _statusFilter;
        set { if (SetField(ref _statusFilter, value)) ApplyFilters(); }
    }

    private bool _followUpsOnly;
    public bool FollowUpsOnly
    {
        get => _followUpsOnly;
        set
        {
            if (!SetField(ref _followUpsOnly, value)) return;
            if (value)
            {
                IsWeekView = false;
                StatusFilter = "All stages";
                SearchText = string.Empty;
            }
            ApplyFilters();
        }
    }

    private string _searchText = string.Empty;
    public string SearchText
    {
        get => _searchText;
        set { SetField(ref _searchText, value); ApplyFilters(); }
    }

    private string _sortBy = "AppliedDate";
    public string SortBy
    {
        get => _sortBy;
        set { SetField(ref _sortBy, value); ApplyFilters(); }
    }

    // ── View mode ───────────────────────────────────────────────────────────
    private bool _isKanbanView;
    public bool IsKanbanView
    {
        get => _isKanbanView;
        set { SetField(ref _isKanbanView, value); ApplyFilters(); }
    }

    private bool _isWeekView;
    public bool IsWeekView
    {
        get => _isWeekView;
        set
        {
            if (SetField(ref _isWeekView, value))
            {
                OnPropertyChanged(nameof(DashboardTitle));
                if (value) FollowUpsOnly = false;
                ApplyScope();
            }
        }
    }

    // ── Header stats ────────────────────────────────────────────────────────
    private int _currentWeekNumber;
    public int CurrentWeekNumber
    {
        get => _currentWeekNumber;
        private set => SetField(ref _currentWeekNumber, value);
    }

    private int _totalApplications;
    public int TotalApplications
    {
        get => _totalApplications;
        private set => SetField(ref _totalApplications, value);
    }

    private int _activeApplications;
    public int ActiveApplications
    {
        get => _activeApplications;
        private set => SetField(ref _activeApplications, value);
    }

    private int _interviewCount;
    public int InterviewCount
    {
        get => _interviewCount;
        private set => SetField(ref _interviewCount, value);
    }

    private int _followUpCount;
    /// <summary>Active applications with no movement for 14+ days.</summary>
    public int FollowUpCount
    {
        get => _followUpCount;
        private set { SetField(ref _followUpCount, value); OnPropertyChanged(nameof(FollowUpLabel)); }
    }

    public string FollowUpLabel => $"Follow-ups due ({FollowUpCount})";

    private string _responseRate = "—";
    public string ResponseRate
    {
        get => _responseRate;
        private set => SetField(ref _responseRate, value);
    }

    private string _offerRate = "—";
    public string OfferRate
    {
        get => _offerRate;
        private set => SetField(ref _offerRate, value);
    }

    public string DashboardTitle => IsWeekView ? $"This week  ·  Week {CurrentWeekNumber}" : "All time";
    public string ResultsLabel => $"{FilteredApplications.Count} of {TotalApplications} applications";
    public bool IsEmpty => !IsBusy && FilteredApplications.Count == 0;
    public string EmptyTitle => TotalApplications == 0
        ? (IsWeekView ? "No applications this week" : "Track your first application")
        : "No matching applications";
    public string EmptyHint => TotalApplications == 0
        ? "Add an application or scan the market for roles that mention your skills."
        : "Clear your filters to see the rest of your applications.";

    // ── Busy / status ────────────────────────────────────────────────────────
    private bool _isBusy;
    public bool IsBusy
    {
        get => _isBusy;
        set { SetField(ref _isBusy, value); OnPropertyChanged(nameof(IsEmpty)); }
    }

    private string _statusMessage = string.Empty;
    public string StatusMessage
    {
        get => _statusMessage;
        set => SetField(ref _statusMessage, value);
    }

    public string[] AllStatuses { get; } = ["All stages", .. Enum.GetNames<ApplicationStatus>()];

    // ── Commands ─────────────────────────────────────────────────────────────
    public AsyncRelayCommand LoadCommand { get; }
    public AsyncRelayCommand RefreshCommand { get; }
    public RelayCommand ClearFilterCommand { get; }
    public AsyncRelayCommand DeleteApplicationCommand { get; }
    public RelayCommand NewApplicationCommand { get; }
    public RelayCommand EditApplicationCommand { get; }
    public RelayCommand ToggleViewCommand { get; }
    public RelayCommand ToggleDashboardViewCommand { get; }

    // ── Events ────────────────────────────────────────────────────────────────
    public event Action<int>? EditApplicationRequested;
    public event Action? NewApplicationRequested;
    public event Action? ApplicationDeleted;

    public DashboardViewModel(IJobApplicationService appService, IInterviewService interviewService, IDialogService dialog)
    {
        _appService = appService;
        _interviewService = interviewService;
        _dialog = dialog;

        UpdateCurrentWeekNumber();

        LoadCommand = new AsyncRelayCommand(LoadDataAsync);
        RefreshCommand = new AsyncRelayCommand(LoadDataAsync);
        ClearFilterCommand = new RelayCommand(ClearFilters);
        DeleteApplicationCommand = new AsyncRelayCommand(row => DeleteAsync((JobApplicationDto)row!),
            row => row is JobApplicationDto);

        NewApplicationCommand = new RelayCommand(() => NewApplicationRequested?.Invoke());
        EditApplicationCommand = new RelayCommand(row =>
            EditApplicationRequested?.Invoke(((JobApplicationDto)row!).Id), row => row is JobApplicationDto);
        ToggleViewCommand = new RelayCommand(() => IsKanbanView = !IsKanbanView);
        ToggleDashboardViewCommand = new RelayCommand(() => IsWeekView = !IsWeekView);

        // Surface sync warnings from background thread back to status bar
        _appService.SyncWarning += msg =>
            System.Windows.Application.Current.Dispatcher.InvokeAsync(() => StatusMessage = $"{msg}");
    }

    /// <summary>Updates the current week number based on today's date.</summary>
    private void UpdateCurrentWeekNumber()
    {
        int newWeekNumber = ISOWeek.GetWeekOfYear(DateTime.Now);
        if (CurrentWeekNumber != newWeekNumber)
        {
            CurrentWeekNumber = newWeekNumber;
            OnPropertyChanged(nameof(DashboardTitle));
        }
    }

    public async Task LoadDataAsync()
    {
        IsBusy = true;
        StatusMessage = "Loading applications...";
        try
        {
            // Update week number in case the app crossed a week boundary
            UpdateCurrentWeekNumber();

            var source = await _appService.GetAllApplicationsAsync();

            // Enrich each row with its interview summary so the right-click menu can decide
            // between "set first interview" and "new / modify" — one query, grouped in memory.
            var interviewsByApp = (await _interviewService.GetAllAsync())
                .GroupBy(i => i.JobApplicationId)
                .ToDictionary(g => g.Key, g => g.ToList());

            Applications.Clear();
            foreach (var app in source)
                Applications.Add(EnrichWithInterviews(app, interviewsByApp));

            ApplyScope();

            // Upcoming interviews strip (next 14 days, independent of week/global toggle)
            var upcoming = await _interviewService.GetUpcomingAsync(14);
            UpcomingInterviews.Clear();
            foreach (var interview in upcoming.Take(6))
                UpcomingInterviews.Add(interview);
            OnPropertyChanged(nameof(HasUpcomingInterviews));

            StatusMessage = "Right-click an application to schedule an interview.";
        }
        catch (Exception ex)
        {
            StatusMessage = $"Error: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>
    /// Returns a copy of the row carrying its interview count and the interview to modify —
    /// the soonest upcoming one, or the most recent if all are in the past.
    /// </summary>
    private static JobApplicationDto EnrichWithInterviews(
        JobApplicationDto app, IReadOnlyDictionary<int, List<InterviewDto>> byApp)
    {
        if (!byApp.TryGetValue(app.Id, out var list) || list.Count == 0)
            return app;

        var target = list.Where(i => !i.IsCompleted && i.ScheduledAt >= DateTime.Now)
                         .OrderBy(i => i.ScheduledAt)
                         .FirstOrDefault()
                     ?? list.OrderByDescending(i => i.ScheduledAt).First();

        return app with
        {
            InterviewCount = list.Count,
            NextInterviewId = target.Id,
            NextInterviewAt = target.ScheduledAt,
            NextInterviewType = target.Type,
        };
    }

    // ── Interview scheduling (right-click on a row) ──────────────────────────

    /// <summary>Adds a new interview to an application and refreshes the board + calendar data.</summary>
    public async Task CreateInterviewAsync(int applicationId, DateTime scheduledAt, InterviewType type)
    {
        await _interviewService.CreateAsync(new CreateInterviewRequest(
            applicationId, scheduledAt, DurationMinutes: 60, type,
            Interviewer: null, LocationOrLink: null, Notes: null));
        await LoadDataAsync();
        StatusMessage = $"Interview scheduled for {scheduledAt:ddd d MMM · HH:mm}";
    }

    /// <summary>Reschedules an existing interview (keeps its other details) and refreshes.</summary>
    public async Task UpdateInterviewDateAsync(int interviewId, DateTime scheduledAt, InterviewType type)
    {
        // Preserve the interview's existing fields; only the date/time and type change here.
        var existing = (await _interviewService.GetAllAsync())
            .FirstOrDefault(i => i.Id == interviewId);

        await _interviewService.UpdateAsync(new UpdateInterviewRequest(
            interviewId, scheduledAt, existing?.DurationMinutes ?? 60, type,
            existing?.Interviewer, existing?.LocationOrLink, existing?.Notes,
            existing?.IsCompleted ?? false));
        await LoadDataAsync();
        StatusMessage = $"Interview moved to {scheduledAt:ddd d MMM · HH:mm}";
    }

    private IReadOnlyList<JobApplicationDto> _scope = [];

    private void ApplyScope()
    {
        var monday = ISOWeek.ToDateTime(ISOWeek.GetYear(DateTime.Today), CurrentWeekNumber, DayOfWeek.Monday);
        _scope = IsWeekView
            ? Applications.Where(a => a.AppliedDate >= monday && a.AppliedDate < monday.AddDays(7)).ToList()
            : Applications;
        TotalApplications = _scope.Count;
        ActiveApplications = _scope.Count(a => a.Status is ApplicationStatus.Applied or ApplicationStatus.Screening
            or ApplicationStatus.Interview or ApplicationStatus.TechnicalTest);
        InterviewCount = _scope.Count(a => a.Status == ApplicationStatus.Interview);
        FollowUpCount = Applications.Count(a => a.NeedsFollowUp);
        var responded = _scope.Count(a => a.Status is not (ApplicationStatus.Applied or ApplicationStatus.Withdrawn));
        var offers = _scope.Count(a => a.Status is ApplicationStatus.Offer or ApplicationStatus.Accepted);
        ResponseRate = TotalApplications > 0 ? $"{responded * 100 / TotalApplications}%" : "—";
        OfferRate = TotalApplications > 0 ? $"{offers * 100 / TotalApplications}%" : "—";
        ApplyFilters();
    }

    private void ApplyFilters()
    {
        var query = _scope.AsEnumerable();
        if (FollowUpsOnly) query = query.Where(a => a.NeedsFollowUp);
        if (Enum.TryParse<ApplicationStatus>(StatusFilter, out var status))
            query = query.Where(a => a.Status == status);

        if (!string.IsNullOrWhiteSpace(SearchText))
        {
            var term = SearchText.Trim();
            query = query.Where(a =>
                a.RoleName.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                a.CompanyName.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                (a.ContactName?.Contains(term, StringComparison.OrdinalIgnoreCase) ?? false));
        }

        query = SortBy switch
        {
            "Company"     => query.OrderBy(a => a.CompanyName),
            "Role"        => query.OrderBy(a => a.RoleName),
            "Days"        => query.OrderByDescending(a => a.DaysSinceApplication),
            "Status"      => query.OrderBy(a => a.Status),
            _             => query.OrderByDescending(a => a.AppliedDate)
        };

        var filtered = query.ToList();

        FilteredApplications.Clear();
        foreach (var app in filtered)
            FilteredApplications.Add(app);

        OnPropertyChanged(nameof(FilteredApplications));
        OnPropertyChanged(nameof(ResultsLabel));
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(EmptyTitle));
        OnPropertyChanged(nameof(EmptyHint));
        BuildKanbanColumns(filtered);
    }

    private void BuildKanbanColumns(List<JobApplicationDto> apps)
    {
        KanbanColumns.Clear();
        var statusOrder = new[]
        {
            ApplicationStatus.Applied,
            ApplicationStatus.Screening,
            ApplicationStatus.Interview,
            ApplicationStatus.TechnicalTest,
            ApplicationStatus.Offer,
            ApplicationStatus.Accepted,
            ApplicationStatus.Rejected,
            ApplicationStatus.Withdrawn,
        };

        foreach (var status in statusOrder)
        {
            var items = apps.Where(a => a.Status == status).ToList();
            if (items.Count == 0) continue;

            var col = new KanbanColumnVm(StatusLabel(status));
            foreach (var item in items)
                col.Items.Add(item);
            KanbanColumns.Add(col);
        }
    }

    private static string StatusLabel(ApplicationStatus s) => s switch
    {
        ApplicationStatus.TechnicalTest => "Tech Test",
        _ => s.ToString()
    };

    private void ClearFilters()
    {
        FollowUpsOnly = false;
        StatusFilter = "All stages";
        SearchText = string.Empty;
        SortBy = "AppliedDate";
    }

    private async Task DeleteAsync(JobApplicationDto row)
    {
        var confirmed = _dialog.Confirm(
            "Delete Application",
            $"Permanently delete \"{row.RoleName}\" at {row.CompanyName}?\n\nThis cannot be undone.");

        if (!confirmed) return;

        try
        {
            await _appService.DeleteAsync(row.Id);
            ApplicationDeleted?.Invoke();
            await LoadDataAsync();
        }
        catch (Exception ex) { _dialog.Alert("Could not delete application", ex.Message); }
    }

    public async Task RefreshAsync() => await LoadDataAsync();
}

/// <summary>Represents a single column in the Kanban board view.</summary>
public class KanbanColumnVm
{
    public string Title { get; }
    public ObservableCollection<JobApplicationDto> Items { get; } = new();

    public KanbanColumnVm(string title) => Title = title;
}
