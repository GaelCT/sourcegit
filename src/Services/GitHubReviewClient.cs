using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using System.Threading;
using System.Threading.Tasks;

namespace SourceGit.Services
{
    internal sealed class GitHubReviewClient(HttpClient httpClient, string token = null)
    {
        public const int PullRequestFileLimit = 3000;

        private static readonly HttpClient AnonymousTransport = new() { Timeout = TimeSpan.FromSeconds(30) };
        private static readonly HttpClient AuthenticatedTransport = new(new SocketsHttpHandler { AllowAutoRedirect = false })
        {
            Timeout = TimeSpan.FromSeconds(30),
        };

        public static GitHubReviewClient Default { get; } = new(AnonymousTransport);

        public GitHubReviewClient WithToken(string value) =>
            new(httpClient == AnonymousTransport ? AuthenticatedTransport : httpClient, value);

        public Task<Models.GitHubPullRequestAuthor> GetAccountAsync(CancellationToken cancellationToken) =>
            GetObjectAsync("user", JsonCodeGen.Default.GitHubPullRequestAuthor, cancellationToken);

        public Task<List<Models.GitHubPullRequest>> ListOpenPullRequestsAsync(
            Models.GitHubRepository repo, CancellationToken token)
        {
            return ReadPagesAsync($"{repo.ApiPath}/pulls?state=open&per_page=100",
                JsonCodeGen.Default.ListGitHubPullRequest, page => page, token);
        }

        public Task<Models.GitHubPullRequest> GetPullRequestAsync(
            Models.GitHubRepository repo, int number, CancellationToken cancellationToken) =>
            GetObjectAsync($"{repo.ApiPath}/pulls/{number}", JsonCodeGen.Default.GitHubPullRequest, cancellationToken);

        public Task<List<Models.GitHubReviewComment>> ListReviewCommentsAsync(
            Models.GitHubRepository repo, int number, CancellationToken cancellationToken) =>
            ReadPagesAsync($"{repo.ApiPath}/pulls/{number}/comments?per_page=100",
                JsonCodeGen.Default.ListGitHubReviewComment, page => page, cancellationToken);

        public Task<List<Models.GitHubReviewReceipt>> ListReviewsAsync(
            Models.GitHubRepository repo, int number, CancellationToken cancellationToken) =>
            ReadPagesAsync($"{repo.ApiPath}/pulls/{number}/reviews?per_page=100",
                JsonCodeGen.Default.ListGitHubReviewReceipt, page => page, cancellationToken);

        public Task<Models.GitHubRepoMergeSettings> GetMergeSettingsAsync(Models.GitHubRepository repo, CancellationToken cancellationToken) =>
            GetObjectAsync(repo.ApiPath, JsonCodeGen.Default.GitHubRepoMergeSettings, cancellationToken);

        public Task<List<Models.GitHubBranchRule>> GetBranchRulesAsync(
            Models.GitHubRepository repo, string branch, CancellationToken cancellationToken) =>
            ReadPagesAsync($"{repo.ApiPath}/rules/branches/{Uri.EscapeDataString(branch)}?per_page=100",
                JsonCodeGen.Default.ListGitHubBranchRule, page => page, cancellationToken);

        public async Task<Models.GitHubReviewReceipt> SubmitReviewAsync(
            Models.GitHubRepository repo, int number, Models.GitHubReviewSubmission review, CancellationToken cancellationToken)
        {
            using var response = await SendAsync(HttpMethod.Post, $"{repo.ApiPath}/pulls/{number}/reviews",
                JsonSerializer.Serialize(review, JsonCodeGen.Default.GitHubReviewSubmission), cancellationToken).ConfigureAwait(false);
            return await ReadBodyAsync(response, JsonCodeGen.Default.GitHubReviewReceipt, cancellationToken).ConfigureAwait(false);
        }

        public async Task<Models.GitHubMergeReceipt> MergeAsync(
            Models.GitHubRepository repo, int number, Models.GitHubMergeSubmission merge, CancellationToken cancellationToken)
        {
            using var response = await SendAsync(HttpMethod.Put, $"{repo.ApiPath}/pulls/{number}/merge",
                JsonSerializer.Serialize(merge, JsonCodeGen.Default.GitHubMergeSubmission), cancellationToken).ConfigureAwait(false);
            return await ReadBodyAsync(response, JsonCodeGen.Default.GitHubMergeReceipt, cancellationToken).ConfigureAwait(false);
        }

        public Task<List<Models.GitHubPullRequestFile>> ListFilesAsync(
            Models.GitHubRepository repo, int number, CancellationToken token)
        {
            return ReadPagesAsync($"{repo.ApiPath}/pulls/{number}/files?per_page=100",
                JsonCodeGen.Default.ListGitHubPullRequestFile, page => page, token);
        }

        public Task<List<Models.GitHubCheckRun>> ListCheckRunsAsync(
            Models.GitHubRepository repo, string sha, CancellationToken token)
        {
            return ReadPagesAsync($"{repo.ApiPath}/commits/{Uri.EscapeDataString(sha)}/check-runs?filter=latest&per_page=100",
                JsonCodeGen.Default.GitHubCheckRunsPage, page => page.CheckRuns, token);
        }

        private async Task<List<TItem>> ReadPagesAsync<TPage, TItem>(
            string path, JsonTypeInfo<TPage> type, Func<TPage, List<TItem>> getItems, CancellationToken token) where TPage : class
        {
            var items = new List<TItem>();
            for (var pageNumber = 1; ; pageNumber++)
            {
                using var response = await SendAsync(HttpMethod.Get, $"{path}&page={pageNumber}", null, token).ConfigureAwait(false);
                var page = await ReadBodyAsync(response, type, token).ConfigureAwait(false);
                if (getItems(page) is not { } pageItems)
                    throw new JsonException("GitHub returned an empty response.");

                items.AddRange(pageItems);
                if (!response.Headers.TryGetValues("Link", out var links) ||
                    !links.Any(link => link.Contains("rel=\"next\"", StringComparison.Ordinal)))
                    return items;
            }
        }

        private async Task<T> GetObjectAsync<T>(string path, JsonTypeInfo<T> type, CancellationToken cancellationToken) where T : class
        {
            using var response = await SendAsync(HttpMethod.Get, path, null, cancellationToken).ConfigureAwait(false);
            return await ReadBodyAsync(response, type, cancellationToken).ConfigureAwait(false);
        }

        private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, string json, CancellationToken cancellationToken)
        {
            using var request = new HttpRequestMessage(method, $"https://api.github.com/{path}");
            request.Headers.Accept.ParseAdd("application/vnd.github+json");
            request.Headers.UserAgent.ParseAdd("SourceGit");
            request.Headers.Add("X-GitHub-Api-Version", "2022-11-28");

            if (!string.IsNullOrEmpty(token))
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            if (json != null)
                request.Content = new StringContent(json, System.Text.Encoding.UTF8, "application/json");

            var response = await httpClient.SendAsync(request, cancellationToken).ConfigureAwait(false);
            if (response.IsSuccessStatusCode)
                return response;

            using (response)
            {
                string message = null;
                try
                {
                    var error = await ReadBodyAsync(response, JsonCodeGen.Default.GitHubApiError, cancellationToken).ConfigureAwait(false);
                    message = error.Message;
                }
                catch (JsonException)
                {
                    // Non-JSON errors still carry their HTTP status.
                }

                var limited = response.Headers.TryGetValues("X-RateLimit-Remaining", out var remaining) && remaining.Contains("0");
                throw new GitHubReviewRequestException(response.StatusCode, message, limited);
            }
        }

        private static async Task<T> ReadBodyAsync<T>(HttpResponseMessage response, JsonTypeInfo<T> type, CancellationToken token) where T : class
        {
            using var body = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
            return await JsonSerializer.DeserializeAsync(body, type, token).ConfigureAwait(false)
                ?? throw new JsonException("GitHub returned an empty response.");
        }
    }

    internal sealed class GitHubReviewRequestException(HttpStatusCode status, string detail, bool rateLimited)
        : HttpRequestException("GitHub rejected the request.", null, status)
    {
        public string Detail { get; } = detail;
        public bool RateLimited { get; } = rateLimited;
    }
}
