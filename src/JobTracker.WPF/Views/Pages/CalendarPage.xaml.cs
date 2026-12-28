using System.Windows;
using System.Windows.Controls;
using JobTracker.Application.DTOs;
using JobTracker.WPF.ViewModels;

namespace JobTracker.WPF.Views.Pages;

public partial class CalendarPage : Page
{
    private readonly CalendarViewModel _vm;

    public CalendarPage(CalendarViewModel vm)
    {
        InitializeComponent();
        _vm = vm;
        DataContext = _vm;
        Loaded += async (_, _) => await _vm.LoadAsync();
    }

    private void OpenInterview_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: InterviewDto interview } &&
            Window.GetWindow(this) is MainWindow main) main.NavigateToEdit(interview.JobApplicationId);
    }
}
