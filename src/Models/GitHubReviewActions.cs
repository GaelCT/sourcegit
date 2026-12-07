using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Text.Json.Serialization;

namespace SourceGit.Models
{
    public record GitHubReviewAnchor(string Path, int Line, string Side)
    {
        public string Location => $"{Path} · {App.Text(Side == "LEFT" ? "GitHubReview.OldLine" : "GitHubReview.NewLine", Line)}";
    }

    public record GitHubInlineDraft(GitHubReviewAnchor Anchor, string Body);

    public sealed class GitHubReviewDraft(string head, string @base)
    {
        public string Head { get; } = head;
        public string Base { get; } = @base;
        public string Body { get; set; } = string.Empty;
        public ObservableCollection<GitHubInlineDraft> Inline { get; } = [];
        public GitHubReviewAnchor EditingAnchor { get; set; }
        public string EditingBody { get; set; } = string.Empty;
        public string PendingMarker { get; set; }
        public bool HasContent => !string.IsNullOrWhiteSpace(Body) || Inline.Count > 0 || EditingAnchor != null || PendingMarker != null;

        public bool Matches(GitHubPullRequest pull) =>
            string.Equals(Head, pull.Head?.Sha, StringComparison.Ordinal) &&
            string.Equals(Base, pull.Base?.Sha, StringComparison.Ordinal);
    }

    public sealed class GitHubReviewComment
    {
        [JsonPropertyName("id")]
        public long Id { get; set; }

        [JsonPropertyName("in_reply_to_id")]
        public long? InReplyTo { get; set; }

        [JsonPropertyName("path")]
        public string Path { get; set; }

        [JsonPropertyName("line")]
        public int? Line { get; set; }

        [JsonPropertyName("original_line")]
        public int? OriginalLine { get; set; }

        [JsonPropertyName("side")]
        public string Side { get; set; }

        [JsonPropertyName("body")]
        public string Body { get; set; }

        [JsonPropertyName("user")]
        public GitHubPullRequestAuthor Author { get; set; }

        public string Location
        {
            get
            {
                if (Line is int line)
                    return new GitHubReviewAnchor(Path, line, Side).Location;
                if (OriginalLine is int original)
                    return App.Text("GitHubReview.OutdatedLocation", new GitHubReviewAnchor(Path, original, Side).Location);
                return Path;
            }
        }
    }

    public record GitHubReviewThread(string Location, IReadOnlyList<GitHubReviewComment> Comments);

    internal sealed class GitHubReviewReceipt
    {
        [JsonPropertyName("id")]
        public long Id { get; set; }

        [JsonPropertyName("state")]
        public string State { get; set; }

        [JsonPropertyName("body")]
        public string Body { get; set; }

        [JsonPropertyName("user")]
        public GitHubPullRequestAuthor Author { get; set; }
    }

    internal sealed record GitHubReviewSubmission(
        [property: JsonPropertyName("commit_id")] string Head,
        [property: JsonPropertyName("event")] string Event,
        [property: JsonPropertyName("body")] string Body,
        [property: JsonPropertyName("comments")] IReadOnlyList<GitHubReviewSubmissionLine> Comments);

    internal sealed record GitHubReviewSubmissionLine(
        [property: JsonPropertyName("path")] string Path,
        [property: JsonPropertyName("line")] int Line,
        [property: JsonPropertyName("side")] string Side,
        [property: JsonPropertyName("body")] string Body);

    internal sealed class GitHubRepoMergeSettings
    {
        [JsonPropertyName("allow_merge_commit")]
        public bool Merge { get; set; }

        [JsonPropertyName("allow_squash_merge")]
        public bool Squash { get; set; }

        [JsonPropertyName("allow_rebase_merge")]
        public bool Rebase { get; set; }

        [JsonPropertyName("permissions")]
        public GitHubRepoPermissions Permissions { get; set; }
    }

    internal sealed class GitHubRepoPermissions
    {
        [JsonPropertyName("push")]
        public bool Push { get; set; }
    }

    internal sealed class GitHubBranchRule
    {
        [JsonPropertyName("type")]
        public string Type { get; set; }

        [JsonPropertyName("parameters")]
        public GitHubBranchRuleParameters Parameters { get; set; }
    }

    internal sealed class GitHubBranchRuleParameters
    {
        [JsonPropertyName("allowed_merge_methods")]
        public List<string> AllowedMergeMethods { get; set; }
    }

    public record GitHubMergeMethod(string Value, string Label);

    internal sealed record GitHubMergeSubmission(
        [property: JsonPropertyName("sha")] string Head,
        [property: JsonPropertyName("merge_method")] string Method);

    internal sealed class GitHubMergeReceipt
    {
        [JsonPropertyName("merged")]
        public bool Merged { get; set; }

        [JsonPropertyName("message")]
        public string Message { get; set; }
    }

    internal sealed class GitHubApiError
    {
        [JsonPropertyName("message")]
        public string Message { get; set; }
    }
}
