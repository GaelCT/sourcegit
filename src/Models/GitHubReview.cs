using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace SourceGit.Models
{
    public partial record GitHubRepository(string RemoteName, string Owner, string Name)
    {
        public string DisplayName => $"{RemoteName} ({Owner}/{Name})";
        public string ApiPath => $"repos/{Uri.EscapeDataString(Owner)}/{Uri.EscapeDataString(Name)}";
        public string GetPullRequestUrl(int number) => $"https://github.com/{Owner}/{Name}/pull/{number}";

        public static GitHubRepository FromRemote(Remote remote)
        {
            if (string.IsNullOrEmpty(remote.URL))
                return null;

            var url = remote.URL;
            const string sshPrefix = "git@github.com:";
            if (url.StartsWith(sshPrefix, StringComparison.OrdinalIgnoreCase))
                url = "ssh://git@github.com/" + url[sshPrefix.Length..];

            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
                !uri.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase) ||
                !(uri.Scheme == Uri.UriSchemeHttps && uri.IsDefaultPort ||
                  uri.Scheme == "ssh" && (uri.IsDefaultPort || uri.Port == 22)))
                return null;

            var match = RepositoryPath().Match(uri.AbsolutePath);
            if (!match.Success)
                return null;

            var name = match.Groups[2].Value;
            if (name.EndsWith(".git", StringComparison.OrdinalIgnoreCase))
                name = name[..^4];
            if (name is "" or "." or "..")
                return null;

            return new GitHubRepository(remote.Name, match.Groups[1].Value, name);
        }

        [GeneratedRegex(@"^/([a-zA-Z0-9-]+)/([a-zA-Z0-9_.-]+)/?$")]
        private static partial Regex RepositoryPath();
    }

    public class GitHubPullRequest
    {
        [JsonPropertyName("number")]
        public int Number { get; set; }

        [JsonPropertyName("title")]
        public string Title { get; set; }

        [JsonPropertyName("head")]
        public GitHubPullRequestRef Head { get; set; }

        [JsonPropertyName("base")]
        public GitHubPullRequestRef Base { get; set; }

        [JsonPropertyName("user")]
        public GitHubPullRequestAuthor Author { get; set; }

        [JsonPropertyName("state")]
        public string State { get; set; }

        [JsonPropertyName("draft")]
        public bool IsDraft { get; set; }

        [JsonPropertyName("merged")]
        public bool IsMerged { get; set; }

        [JsonPropertyName("mergeable")]
        public bool? Mergeable { get; set; }

        [JsonPropertyName("mergeable_state")]
        public string MergeState { get; set; }

        public string DisplayTitle => $"#{Number} {Title}";
        public string BranchSummary => $"{Head?.Label} → {Base?.Label}";
    }

    public class GitHubPullRequestRef
    {
        [JsonPropertyName("sha")]
        public string Sha { get; set; }

        [JsonPropertyName("label")]
        public string Label { get; set; }

        [JsonPropertyName("ref")]
        public string Ref { get; set; }
    }

    public class GitHubPullRequestAuthor
    {
        [JsonPropertyName("login")]
        public string Login { get; set; }
    }

    public class GitHubPullRequestFile
    {
        [JsonPropertyName("filename")]
        public string Path { get; set; }

        [JsonPropertyName("previous_filename")]
        public string PreviousPath { get; set; }

        [JsonPropertyName("status")]
        public string Status { get; set; }

        [JsonPropertyName("additions")]
        public int Additions { get; set; }

        [JsonPropertyName("deletions")]
        public int Deletions { get; set; }

        [JsonPropertyName("patch")]
        public string Patch { get; set; }

        public string DisplayPath => string.IsNullOrEmpty(PreviousPath) ? Path : $"{PreviousPath} → {Path}";
        public string DisplayChanges => $"+{Additions}  −{Deletions}";
    }

    public class GitHubCheckRun
    {
        [JsonPropertyName("name")]
        public string Name { get; set; }

        [JsonPropertyName("status")]
        public string Status { get; set; }

        [JsonPropertyName("conclusion")]
        public string Conclusion { get; set; }

        [JsonPropertyName("html_url")]
        public string HtmlUrl { get; set; }

        public Uri Link => Uri.TryCreate(HtmlUrl, UriKind.Absolute, out var uri) &&
            uri.Scheme == Uri.UriSchemeHttps && uri.IsDefaultPort &&
            uri.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase) &&
            string.IsNullOrEmpty(uri.UserInfo) ? uri : null;

        public bool CanOpen => Link != null;

        public string DisplayStatus => Status == "completed" && !string.IsNullOrEmpty(Conclusion)
            ? Conclusion.Replace('_', ' ')
            : Status?.Replace('_', ' ');
    }

    public class GitHubCheckRunsPage
    {
        [JsonPropertyName("check_runs")]
        public List<GitHubCheckRun> CheckRuns { get; set; }
    }
}
