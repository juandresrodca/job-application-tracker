using System.Net.Http;
using FluentAssertions;
using JobTracker.Application.DTOs;
using JobTracker.Application.Interfaces;
using JobTracker.Application.Services;
using JobTracker.Domain.Entities;
using JobTracker.Domain.Enums;
using JobTracker.Domain.Interfaces;
using JobTracker.WPF.ViewModels;
using Moq;
using Xunit;

namespace JobTracker.Tests.Services;

public class MarketScanTests
{
    private readonly Mock<IJobDiscoveryService> _source = new();
    private readonly Mock<ISettingsService> _settings = new();
    private readonly Mock<IJobApplicationService> _applications = new();

    private static readonly DiscoveredJobDto First = new(1, "Platform engineer", "Dublin",
        "https://example.com/job?gh_jid=1", "C# and SQL", DateTime.Today.AddDays(-2), "Example");
    private static readonly DiscoveredJobDto Second = new(2, "Developer", "Remote, Ireland",
        "https://example.com/job?gh_jid=2", "SQL", DateTime.Today);

    private MarketScanService Market => new(_source.Object, new MatchScoreService());

    private DiscoverViewModel CreateViewModel()
    {
        _settings.SetupAllProperties();
        var skills = new Mock<ISkillRepository>();
        skills.Setup(r => r.GetAllAsync()).ReturnsAsync([new Skill { Name = "C#" }, new Skill { Name = "SQL" }]);
        _applications.Setup(a => a.GetAllApplicationsAsync()).ReturnsAsync([]);
        _source.Setup(s => s.GetJobsAsync("example", It.IsAny<CancellationToken>())).ReturnsAsync([Second, First]);
        return new DiscoverViewModel(Market, skills.Object, new MatchScoreService(), _applications.Object,
            _settings.Object) { Boards = "example" };
    }

    [Theory]
    [InlineData("")]
    [InlineData("  , ; ")]
    [InlineData("../bad")]
    [InlineData("https://example.com")]
    [InlineData("a,b,c,d,e,f,g,h,i,j,k,l,m")]
    public async Task Invalid_input_makes_no_requests(string boards)
    {
        await Assert.ThrowsAsync<ArgumentException>(() => Market.ScanAsync(boards, [], default));
        _source.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Scan_deduplicates_boards_and_postings_and_keeps_partial_results()
    {
        _source.Setup(s => s.GetJobsAsync("example", It.IsAny<CancellationToken>())).ReturnsAsync([First, Second]);
        _source.Setup(s => s.GetJobsAsync("another", It.IsAny<CancellationToken>())).ReturnsAsync(
            [First with { Url = First.Url + "&gh_src=tracking" }, First with { Url = "file:///test" }]);
        _source.Setup(s => s.GetJobsAsync("down", It.IsAny<CancellationToken>())).ThrowsAsync(new HttpRequestException());
        var result = await Market.ScanAsync(" Example,EXAMPLE; another down", ["SQL", "sql", "C#"], default);

        result.BoardCount.Should().Be(3);
        result.FailedBoards.Should().Equal("down");
        result.Listings.Select(l => l.Job).Should().Equal(First, Second);
        result.Listings[0].Skills.Should().Equal("SQL", "C#");
        result.Listings[0].Company.Should().Be("Example");
        result.Listings[1].Remote.Should().BeTrue();
        _source.Verify(s => s.GetJobsAsync("example", It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Filters_ranking_and_skill_counts_reuse_results_and_match_existing_urls()
    {
        var vm = CreateViewModel();
        _applications.Setup(a => a.GetAllApplicationsAsync()).ReturnsAsync(
            [new JobApplicationDto(7, First.Title, "Example", ApplicationStatus.Applied, DateTime.Today, 0,
                null, null, [], null, false, null, JobPostingUrl: First.Url + "&utm_source=abc")]);

        await vm.ScanAsync();

        vm.Results.First().TrackedId.Should().Be(7);
        vm.SkillTrends.Should().Contain("SQL  2");
        vm.NewestFirst = true;
        vm.Results.First().Dto.Should().Be(Second);
        vm.HideTracked = true;
        vm.Results.Should().ContainSingle().Which.Dto.Should().Be(Second);
        vm.SkillTrends.Should().NotContain("C#");
        vm.RemoteOnly = true;
        vm.Location = "ireland";
        vm.Keyword = "sql";
        vm.Results.Should().ContainSingle();
        vm.Keyword = "platform";
        vm.Results.Should().BeEmpty();
        vm.ClearCommand.Execute(null);
        vm.Results.Should().HaveCount(2);
        _settings.Object.MarketBoards.Should().Be("example");
        _source.Verify(s => s.GetJobsAsync("example", It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Cancelling_an_inflight_scan_retains_the_last_results()
    {
        var vm = CreateViewModel();
        await vm.ScanAsync();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _source.Setup(s => s.GetJobsAsync("slow", It.IsAny<CancellationToken>()))
            .Returns(async (string _, CancellationToken ct) =>
            {
                started.SetResult();
                await Task.Delay(Timeout.Infinite, ct);
                return Array.Empty<DiscoveredJobDto>();
            });
        vm.Boards = "slow";
        var scan = vm.ScanAsync();
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        vm.CancelScan();
        await scan.WaitAsync(TimeSpan.FromSeconds(5));
        vm.Results.Should().HaveCount(2);
        vm.IsBusy.Should().BeFalse();
        vm.StatusMessage.Should().Contain("cancelled");
        _settings.Object.MarketBoards.Should().Be("example");
    }

    [Fact]
    public async Task All_boards_unavailable_preserves_earlier_listings_and_board_preferences()
    {
        var vm = CreateViewModel();
        await vm.ScanAsync();
        _source.Setup(s => s.GetJobsAsync("timeout", It.IsAny<CancellationToken>())).ThrowsAsync(new TaskCanceledException());
        vm.Boards = "timeout";
        await vm.ScanAsync();

        vm.Results.Should().HaveCount(2);
        vm.StatusMessage.Should().Contain("timeout").And.Contain("previous results");
        _settings.Object.MarketBoards.Should().Be("example");
    }

    [Fact]
    public async Task Browser_carries_the_company_and_clears_the_previous_scan_on_navigation()
    {
        var vm = CreateViewModel();
        var tracked = new List<DiscoveredJobVm>();
        vm.TrackRequested += tracked.Add;
        await vm.ApplyScanAsync(First.Title, First.CompanyName, First.DescriptionText, First.Url);
        vm.TrackScanned();
        vm.ClearPageScan();
        vm.TrackScanned();
        tracked.Should().ContainSingle().Which.Company.Should().Be("Example");
        vm.HasScan.Should().BeFalse();
        vm.ScannedSkills.Should().BeEmpty();
    }
}
