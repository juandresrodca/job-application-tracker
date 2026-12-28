using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using JobTracker.Application.Interfaces;

namespace JobTracker.Application.Services;

public record MarketListing(DiscoveredJobDto Job, string Company, IReadOnlyList<string> Skills)
{
    public bool Remote => Regex.IsMatch($"{Job.Location} {Job.Title}", @"\bremote\b", RegexOptions.IgnoreCase);
}

public record MarketScan(IReadOnlyList<MarketListing> Listings, IReadOnlyList<string> FailedBoards, int BoardCount);

/// <summary>Combines independent public boards without transmitting the applicant's skills or filters.</summary>
public class MarketScanService(IJobDiscoveryService discovery, IMatchScoreService matchScore)
{
    public static string[] ParseBoards(string input)
    {
        var boards = input.Split([',', ';', ' ', '\t', '\n', '\r'], StringSplitOptions.RemoveEmptyEntries)
            .Select(b => b.ToLowerInvariant()).Distinct().ToArray();
        if (boards.Length is 0 or > 12 || boards.Any(b => !Regex.IsMatch(b, "^[a-z0-9][a-z0-9_-]{0,79}$")))
            throw new ArgumentException("Enter 1–12 Greenhouse board names, separated by commas. Use names like monzo, not full links.");
        return boards;
    }

    // Keep job identifiers in the query string, e.g. ?gh_jid=123 on a custom careers site.
    public static string? PostingKey(string? url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
            uri.Scheme is not ("https" or "http") || string.IsNullOrEmpty(uri.Host)) return null;

        var query = uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries)
            .Where(p => !p.StartsWith("utm_", StringComparison.OrdinalIgnoreCase)
                     && !p.StartsWith("gh_src=", StringComparison.OrdinalIgnoreCase))
            .Order(StringComparer.Ordinal);
        return uri.GetLeftPart(UriPartial.Path).TrimEnd('/') + "?" + string.Join("&", query) + uri.Fragment;
    }

    public async Task<MarketScan> ScanAsync(string input, IEnumerable<string> skillNames, CancellationToken ct)
    {
        var boards = ParseBoards(input);
        var skills = skillNames.Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(name => new SkillMatchInput(name, true)).ToArray();

        using var limit = new SemaphoreSlim(3);
        async Task<(string Board, IReadOnlyList<DiscoveredJobDto>? Jobs)> LoadAsync(string board)
        {
            await limit.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                return (board, await discovery.GetJobsAsync(board, ct).ConfigureAwait(false));
            }
            catch (Exception ex) when (ex is HttpRequestException or JsonException or OperationCanceledException)
            {
                ct.ThrowIfCancellationRequested();
                return (board, null);
            }
            finally { limit.Release(); }
        }

        var batches = await Task.WhenAll(boards.Select(LoadAsync)).ConfigureAwait(false);
        var failures = batches.Where(b => b.Jobs is null).Select(b => b.Board).ToArray();
        var seen = new HashSet<string>();
        var listings = new List<MarketListing>();
        foreach (var (board, jobs) in batches)
        {
            if (jobs is null) continue;
            foreach (var job in jobs)
            {
                ct.ThrowIfCancellationRequested();
                if (PostingKey(job.Url) is not { } key || !seen.Add(key)) continue;
                var company = string.IsNullOrWhiteSpace(job.CompanyName)
                    ? char.ToUpperInvariant(board[0]) + board[1..] : job.CompanyName.Trim();
                var match = matchScore.Compute(job.DescriptionText, skills);
                listings.Add(new MarketListing(job, company, match.MatchedSkills));
            }
        }
        ct.ThrowIfCancellationRequested();
        return new MarketScan(listings, failures, boards.Length);
    }
}
