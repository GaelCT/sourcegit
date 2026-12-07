using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using System.Threading;
using System.Threading.Tasks;

namespace SourceGit.Services
{
    internal sealed class GitHubReviewClient(HttpClient httpClient)
    {
        public const int PullRequestFileLimit = 3000;

        public static GitHubReviewClient Default { get; } = new(new HttpClient
        {
            Timeout = TimeSpan.FromSeconds(30),
        });

        public Task<List<Models.GitHubPullRequest>> ListOpenPullRequestsAsync(
            Models.GitHubRepository repo, CancellationToken token)
        {
            return ReadPagesAsync($"{repo.ApiPath}/pulls?state=open&per_page=100",
                JsonCodeGen.Default.ListGitHubPullRequest, page => page, token);
        }

        public async Task<Models.GitHubPullRequest> GetPullRequestAsync(
            Models.GitHubRepository repo, int number, CancellationToken token)
        {
            using var response = await GetAsync($"{repo.ApiPath}/pulls/{number}", token).ConfigureAwait(false);
            return await ReadBodyAsync(response, JsonCodeGen.Default.GitHubPullRequest, token).ConfigureAwait(false);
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
                using var response = await GetAsync($"{path}&page={pageNumber}", token).ConfigureAwait(false);
                var page = await ReadBodyAsync(response, type, token).ConfigureAwait(false);
                if (getItems(page) is not { } pageItems)
                    throw new JsonException("GitHub returned an empty response.");

                items.AddRange(pageItems);
                if (!response.Headers.TryGetValues("Link", out var links) ||
                    !links.Any(link => link.Contains("rel=\"next\"", StringComparison.Ordinal)))
                    return items;
            }
        }

        private async Task<HttpResponseMessage> GetAsync(string path, CancellationToken token)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, $"https://api.github.com/{path}");
            request.Headers.Accept.ParseAdd("application/vnd.github+json");
            request.Headers.UserAgent.ParseAdd("SourceGit");
            request.Headers.Add("X-GitHub-Api-Version", "2022-11-28");

            var response = await httpClient.SendAsync(request, token).ConfigureAwait(false);
            if (response.IsSuccessStatusCode)
                return response;

            using (response)
                return response.EnsureSuccessStatusCode();
        }

        private static async Task<T> ReadBodyAsync<T>(HttpResponseMessage response, JsonTypeInfo<T> type, CancellationToken token) where T : class
        {
            using var body = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
            return await JsonSerializer.DeserializeAsync(body, type, token).ConfigureAwait(false)
                ?? throw new JsonException("GitHub returned an empty response.");
        }
    }
}
