using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media.Animation;
using JobTracker.Application.Interfaces;
using JobTracker.WPF.Interfaces;
using JobTracker.WPF.ViewModels;
using JobTracker.WPF.Views.Pages;
using Microsoft.Extensions.DependencyInjection;

namespace JobTracker.WPF;

public partial class MainWindow : Window, INotifyPropertyChanged
{
    private readonly IServiceProvider _services;
    private DiscoverPage? _discoverPage;

    private string _weekInfo = string.Empty;
    public string WeekInfo
    {
        get => _weekInfo;
        set { _weekInfo = value; OnPropertyChanged(); }
    }

    public record ActivityBar(string Day, string Summary, double Height, double Opacity);
    public IReadOnlyList<ActivityBar> DailyActivity { get; private set; } = [];

    private string _weekStats = string.Empty;
    public string WeekStats
    {
        get => _weekStats;
        set { _weekStats = value; OnPropertyChanged(); }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnPropertyChanged([CallerMemberName] string? name = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    public ICommand NavigateCommand { get; }
    public ICommand RefreshCommand { get; }
    public ICommand HelpCommand { get; }

    public MainWindow(IServiceProvider services)
    {
        _services = services;
        InitializeComponent();
        NavigateCommand = new RelayCommand(Navigate);
        RefreshCommand = new RelayCommand(async () => await RefreshAsync());
        HelpCommand = new RelayCommand(ShowHelp);
        DataContext = this;
        MainFrame.Navigated += (_, e) =>
        {
            // The navigation rail owns history. Keep one discovery session, release old forms.
            while (MainFrame.RemoveBackEntry() is not null) { }
            var destination = e.Content switch
            {
                DashboardPage => DashboardNav,
                DiscoverPage => DiscoverNav,
                CalendarPage => CalendarNav,
                CompaniesPage => CompaniesNav,
                ContactsPage => ContactsNav,
                SkillsPage => SkillsNav,
                SettingsPage => SettingsNav,
                _ => null
            };
            foreach (var item in new[] { DashboardNav, DiscoverNav, CalendarNav, CompaniesNav, ContactsNav, SkillsNav, SettingsNav })
                item.IsChecked = item == destination;

            if (SystemParameters.ClientAreaAnimation)
            {
                var fade = new DoubleAnimation(0.55, 1, TimeSpan.FromMilliseconds(180))
                {
                    EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut },
                    FillBehavior = FillBehavior.Stop
                };
                MainFrame.BeginAnimation(OpacityProperty, fade);
            }
            _ = UpdateWeekStatsAsync();
        };

        // Match the OS title bar to the dark app chrome (Win10 20H1+/Win11)
        SourceInitialized += (_, _) => TryEnableDarkTitleBar();

        Loaded += (_, _) => Navigate("Dashboard");
    }

    // ── Dark window chrome ───────────────────────────────────────────────────
    [System.Runtime.InteropServices.DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    private void TryEnableDarkTitleBar()
    {
        try
        {
            var hwnd = new System.Windows.Interop.WindowInteropHelper(this).Handle;
            if (hwnd == IntPtr.Zero) return;

            int useDark = 1;
            // 20 = DWMWA_USE_IMMERSIVE_DARK_MODE (19 on early Win10 20H1 builds)
            if (DwmSetWindowAttribute(hwnd, 20, ref useDark, sizeof(int)) != 0)
                DwmSetWindowAttribute(hwnd, 19, ref useDark, sizeof(int));
        }
        catch
        {
            // Cosmetic only — a light title bar is not worth crashing over.
        }
    }

    private void Navigate(object? parameter)
    {
        System.Windows.Controls.Page page = parameter?.ToString() switch
        {
            "Dashboard"      => CreatePage<DashboardPage>(),
            "NewApplication" => CreatePage<ApplicationFormPage>(vm =>
                                    ((ApplicationFormViewModel)vm.DataContext!).InitializeForCreateAsync()),
            "Companies"      => CreatePage<CompaniesPage>(),
            "Contacts"       => CreatePage<ContactsPage>(),
            "Skills"         => CreatePage<SkillsPage>(),
            "Discover"       => _discoverPage ??= CreatePage<DiscoverPage>(),
            "Calendar"       => CreatePage<CalendarPage>(),
            "Settings"       => CreatePage<SettingsPage>(),
            _                => CreatePage<DashboardPage>()
        };

        MainFrame.Navigate(page);
    }

    private T CreatePage<T>() where T : System.Windows.Controls.Page
        => _services.GetRequiredService<T>();

    private T CreatePage<T>(Func<T, Task> init) where T : System.Windows.Controls.Page
    {
        var page = _services.GetRequiredService<T>();
        _ = init(page);
        return page;
    }

    private async Task RefreshAsync()
    {
        await UpdateWeekStatsAsync();
        // Refresh the current page if it has a refresh method
        if (MainFrame.Content is System.Windows.Controls.Page page &&
            page.DataContext is IRefreshable refreshable)
        {
            await refreshable.RefreshAsync();
        }
    }

    internal async Task UpdateWeekStatsAsync()
    {
        try
        {
            WeekInfo = $"Week {ISOWeek.GetWeekOfYear(DateTime.Today)}  ·  {DateTime.Today:MMM yyyy}";
            var svc = _services.GetRequiredService<IJobApplicationService>();
            var apps = (await svc.GetCurrentWeekApplicationsAsync()).ToList();
            WeekStats = apps.Count == 1 ? "1 application" : $"{apps.Count} applications";
            var monday = DateTime.Today.AddDays(-((int)DateTime.Today.DayOfWeek + 6) % 7);
            var byDate = apps.GroupBy(a => a.AppliedDate.Date).ToDictionary(g => g.Key, g => g.Count());
            var peak = byDate.Values.DefaultIfEmpty(1).Max();
            DailyActivity = Enumerable.Range(0, 7).Select(offset =>
            {
                var day = monday.AddDays(offset);
                int count = byDate.GetValueOrDefault(day);
                return new ActivityBar(day.ToString("ddd")[..1], $"{day:ddd d MMM}  ·  {count}",
                    3 + 23.0 * count / peak, count == 0 ? 0.26 : 1);
            }).ToArray();
            OnPropertyChanged(nameof(DailyActivity));
        }
        catch
        {
            WeekStats = "—";
        }
    }

    private void ShowHelp()
    {
        var helpWindow = new HelpWindow
        {
            Owner = this,
            WindowStartupLocation = WindowStartupLocation.CenterOwner
        };
        helpWindow.ShowDialog();
    }

    // Allow navigation to an edit form from other pages
    public void NavigateToEdit(int applicationId)
    {
        var page = _services.GetRequiredService<ApplicationFormPage>();
        _ = ((ApplicationFormViewModel)page.DataContext!).InitializeForEditAsync(applicationId);
        MainFrame.Navigate(page);
    }

    /// <summary>Opens the New Application form pre-filled from a discovered job listing.</summary>
    public void NavigateToNewFromDiscovery(DiscoveredJobVm job)
    {
        var page = _services.GetRequiredService<ApplicationFormPage>();
        page.ReturnDestination = "Discover";
        var vm = (ApplicationFormViewModel)page.DataContext!;
        _ = job.TrackedId is { } id
            ? vm.InitializeForEditAsync(id)
            : vm.InitializeFromDiscoveryAsync(job.Title, job.Dto.DescriptionText, job.Url, job.Company, job.Listing.Remote);
        MainFrame.Navigate(page);
    }
}
