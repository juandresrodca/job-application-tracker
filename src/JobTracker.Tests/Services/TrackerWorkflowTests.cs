using FluentAssertions;
using JobTracker.Application.DTOs;
using JobTracker.Application.Interfaces;
using JobTracker.Application.Services;
using JobTracker.Domain.Entities;
using JobTracker.Domain.Enums;
using JobTracker.Domain.Interfaces;
using JobTracker.WPF.Services;
using JobTracker.WPF.ViewModels;
using Moq;
using Xunit;

namespace JobTracker.Tests.Services;

public class TrackerWorkflowTests
{
    private static readonly JobApplicationDto Role = new(12, "Developer", "Kite", ApplicationStatus.Applied,
        DateTime.Today.AddDays(-25), 25, "Jo", null, ["C#"], null, false, null, 25, true,
        JobPostingUrl: "https://example.org/1", JobDescription: "C# and SQL", CompanyId: 2, ContactId: 8);

    private readonly Mock<IJobApplicationService> _apps = new();
    private readonly Mock<IInterviewService> _interviews = new();

    private ApplicationFormViewModel Form()
    {
        var companies = new Mock<ICompanyRepository>();
        companies.Setup(r => r.GetAllAsync()).ReturnsAsync([new Company { Id = 2, Name = "Kite" }]);
        var contacts = new Mock<IContactRepository>();
        contacts.Setup(r => r.GetAllAsync()).ReturnsAsync(
            [new Contact { Id = 7, Name = "Jo" }, new Contact { Id = 8, Name = "Jo" }]);
        var skills = new Mock<ISkillRepository>();
        skills.Setup(r => r.GetAllAsync()).ReturnsAsync([new Skill { Id = 1, Name = "C#" }, new Skill { Id = 2, Name = "SQL" }]);
        _interviews.Setup(s => s.GetByApplicationAsync(12)).ReturnsAsync([]);
        return new ApplicationFormViewModel(_apps.Object, companies.Object, contacts.Object, skills.Object,
            Mock.Of<ISettingsService>(), Mock.Of<IPdfExtractionService>(), Mock.Of<IEmailExtractionService>(),
            new MatchScoreService(), _interviews.Object, Mock.Of<IDialogService>());
    }

    [Fact]
    public async Task Edit_restores_posting_fields_and_resolves_duplicate_contact_names_by_id()
    {
        _apps.Setup(s => s.GetByIdAsync(12)).ReturnsAsync(Role);
        var form = Form();
        await form.InitializeForEditAsync(12);
        form.JobDescription.Should().Be(Role.JobDescription);
        form.JobPostingUrl.Should().Be(Role.JobPostingUrl);
        form.SelectedCompany!.Id.Should().Be(2);
        form.SelectedContact!.Id.Should().Be(8);
        form.Skills.Single(s => s.IsSelected).Name.Should().Be("C#");
    }

    [Fact]
    public async Task Discovery_suggests_new_company_and_requires_applicant_skill_confirmation()
    {
        var form = Form();
        await form.InitializeFromDiscoveryAsync("Engineer", "SQL", "https://example.org", "Orbit", true);
        form.NewCompanyName.Should().Be("Orbit");
        form.IsCreatingNewCompany.Should().BeTrue();
        form.IsRemote.Should().BeTrue();
        form.Skills.Should().OnlyContain(s => !s.IsSelected);
        form.MissingSkillsText.Should().Contain("SQL");
    }

    [Fact]
    public async Task Company_edit_keeps_notes_and_targets_the_original_record_after_selection_changes()
    {
        var companies = new Mock<ICompanyRepository>();
        companies.Setup(r => r.GetAllAsync()).ReturnsAsync([
            new Company { Id = 1, Name = "First", Notes = "Call next week" },
            new Company { Id = 2, Name = "Second" }
        ]);
        var vm = new CompaniesViewModel(companies.Object, Mock.Of<IDialogService>());
        await vm.RefreshAsync();
        vm.SelectedCompany = vm.Companies[0];
        vm.EditCommand.Execute(null);
        vm.EditNotes.Should().Be("Call next week");
        vm.SelectedCompany = vm.Companies[1];
        vm.EditName = "Updated";
        vm.SaveCommand.Execute(null);
        companies.Verify(r => r.UpdateAsync(It.Is<Company>(c =>
            c.Id == 1 && c.Name == "Updated" && c.Notes == "Call next week")), Times.Once);
    }

    [Fact]
    public async Task Follow_ups_span_weeks_and_edit_uses_the_clicked_row()
    {
        var recent = Role with { Id = 13, AppliedDate = DateTime.Today, NeedsFollowUp = false };
        _apps.Setup(s => s.GetAllApplicationsAsync()).ReturnsAsync([Role, recent]);
        _interviews.Setup(s => s.GetAllAsync()).ReturnsAsync([]);
        _interviews.Setup(s => s.GetUpcomingAsync(14)).ReturnsAsync([]);
        var dash = new DashboardViewModel(_apps.Object, _interviews.Object, Mock.Of<IDialogService>());
        await dash.LoadDataAsync();

        dash.IsWeekView = true;
        dash.FilteredApplications.Should().ContainSingle().Which.Id.Should().Be(13);
        dash.FollowUpCount.Should().Be(1);
        dash.FollowUpsOnly = true;
        dash.FilteredApplications.Should().ContainSingle().Which.Id.Should().Be(12);
        dash.ClearFilterCommand.Execute(null);
        dash.FilteredApplications.Should().HaveCount(2);
        int edited = 0;
        dash.EditApplicationRequested += id => edited = id;
        dash.EditApplicationCommand.Execute(recent);
        edited.Should().Be(13);
    }
}
