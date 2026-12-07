using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

using SourceGit.Models;
using SourceGit.Services;

namespace SourceGit.ViewModels
{
    public partial class GitHubReview
    {
        public bool IsConnected => _account != null;
        public string AccountLabel => _account == null
            ? App.Text("GitHubReview.Connect")
            : App.Text("GitHubReview.ConnectedAccount", _account.Login);

        public bool IsBusy
        {
            get => _isBusy;
            private set
            {
                if (SetProperty(ref _isBusy, value))
                    NotifyReviewState();
            }
        }

        public string ActionStatus
        {
            get => _actionStatus;
            private set => SetProperty(ref _actionStatus, value);
        }

        public string ThreadsStatus
        {
            get => _threadsStatus;
            private set => SetProperty(ref _threadsStatus, value);
        }

        public List<GitHubReviewThread> Threads
        {
            get => _threads;
            private set => SetProperty(ref _threads, value);
        }

        public string MergeStatus
        {
            get => _mergeStatus;
            private set => SetProperty(ref _mergeStatus, value);
        }

        public List<GitHubMergeMethod> MergeMethods
        {
            get => _mergeMethods;
            private set => SetProperty(ref _mergeMethods, value);
        }

        public GitHubMergeMethod SelectedMergeMethod
        {
            get => _selectedMergeMethod;
            set
            {
                if (SetProperty(ref _selectedMergeMethod, value))
                    NotifyReviewState();
            }
        }

        public string ReviewBody
        {
            get => _draft?.Body ?? string.Empty;
            set
            {
                if (CanEditDraft && !string.Equals(_draft.Body, value, StringComparison.Ordinal))
                {
                    _draft.Body = value ?? string.Empty;
                    OnPropertyChanged();
                    NotifyReviewState();
                }
            }
        }

        public IEnumerable<GitHubInlineDraft> InlineDrafts => _draft?.Inline ?? Enumerable.Empty<GitHubInlineDraft>();
        public GitHubReviewAnchor InlineAnchor => _draft?.EditingAnchor;
        public string InlineBody
        {
            get => _draft?.EditingBody ?? string.Empty;
            set
            {
                if (CanEditDraft && InlineAnchor != null &&
                    !string.Equals(_draft.EditingBody, value, StringComparison.Ordinal))
                {
                    _draft.EditingBody = value ?? string.Empty;
                    OnPropertyChanged();
                    OnPropertyChanged(nameof(CanAddInline));
                }
            }
        }

        public bool HasInlineAnchor => InlineAnchor != null;
        public bool CanAddInline => CanEditDraft && HasInlineAnchor && !string.IsNullOrWhiteSpace(InlineBody);
        public bool HasUnconfirmedSubmission => _draft?.PendingMarker != null;
        public bool CanCheckSubmission => HasUnconfirmedSubmission && !IsBusy;
        public bool CanDiscardDraft => !IsBusy && !HasUnconfirmedSubmission && _draft is { HasContent: true };
        public bool CanEditDraft => IsConnected && !IsBusy && !HasUnconfirmedSubmission && _draft != null &&
            _reviewedPull is { State: "open", IsMerged: false, Head.Sha: { Length: > 0 }, Base.Sha: { Length: > 0 } } &&
            _draft.Matches(_reviewedPull);

        public bool CanComment => CanEditDraft && !HasInlineAnchor && _draft.HasContent;
        public bool CanApprove => CanEditDraft && !HasInlineAnchor &&
            !string.Equals(SelectedPullRequest?.Author?.Login, _account?.Login, StringComparison.OrdinalIgnoreCase);
        public bool CanRequestChanges => CanApprove && _draft.HasContent;
        public bool CanMerge => !IsBusy && IsConnected && _reviewedPull is { State: "open" } &&
            MergeMethods.Contains(SelectedMergeMethod);
        public string DraftNotice => HasUnconfirmedSubmission
            ? App.Text("GitHubReview.UnconfirmedReview")
            : _draft is { HasContent: true } && SelectedPullRequest != null && !_draft.Matches(SelectedPullRequest)
                ? App.Text("GitHubReview.StaleDraft")
                : string.Empty;

        public async Task<bool> ConnectAsync(string value)
        {
            var token = value?.Trim();
            if (IsBusy || string.IsNullOrEmpty(token))
                return false;
            if (token.Any(ch => !char.IsAsciiLetterOrDigit(ch) && ch != '_' && ch != '-'))
            {
                ActionStatus = App.Text("GitHubReview.InvalidToken");
                return false;
            }

            IsBusy = true;
            try
            {
                var client = _anonymousClient.WithToken(token);
                var account = await client.GetAccountAsync(CancellationToken.None);
                if (string.IsNullOrEmpty(account.Login))
                {
                    ActionStatus = App.Text("GitHubReview.InvalidToken");
                    return false;
                }

                _client = client;
                _account = account;
                NotifyAccount();
                ActionStatus = App.Text("GitHubReview.ConnectionReady", account.Login);
            }
            catch (Exception error) when (IsGitHubReadError(error))
            {
                ActionStatus = GetReadError(error);
                return false;
            }
            finally
            {
                IsBusy = false;
            }

            await RefreshAsync();
            return true;
        }

        public async Task DisconnectAsync()
        {
            if (IsBusy)
                return;

            _account = null;
            _client = _anonymousClient;
            NotifyAccount();
            ActionStatus = string.Empty;
            await RefreshAsync();
        }

        public bool StartInlineDraft(TextDiffContext expectedDiff, Models.TextDiffLine line)
        {
            var isLeft = line.Type == Models.TextDiffLineType.Deleted;
            var number = isLeft ? line.OldLineNumber : line.NewLineNumber;
            if (!CanEditDraft || !ReferenceEquals(Diff, expectedDiff) || SelectedFile == null ||
                number <= 0 || (HasInlineAnchor && !string.IsNullOrWhiteSpace(InlineBody)))
                return false;

            _draft.EditingAnchor = new GitHubReviewAnchor(SelectedFile.Path, number, isLeft ? "LEFT" : "RIGHT");
            NotifyDraft();
            return true;
        }

        public void AddInlineDraft()
        {
            if (!CanAddInline)
                return;

            _draft.Inline.Add(new GitHubInlineDraft(InlineAnchor, InlineBody.Trim()));
            CancelInlineDraft();
        }

        public void CancelInlineDraft()
        {
            if (!CanEditDraft)
                return;

            _draft.EditingAnchor = null;
            _draft.EditingBody = string.Empty;
            NotifyDraft();
        }

        public void RemoveInlineDraft(GitHubInlineDraft line)
        {
            if (CanEditDraft && _draft.Inline.Remove(line))
                NotifyReviewState();
        }

        public void DiscardDraft()
        {
            if (!CanDiscardDraft || !TryGetDraftKey(out var key))
                return;

            _drafts.Remove(key);
            SelectDraft();
        }

        public async Task SubmitReviewAsync(string decision)
        {
            var allowed = decision switch
            {
                "COMMENT" => CanComment,
                "APPROVE" => CanApprove,
                "REQUEST_CHANGES" => CanRequestChanges,
                _ => false,
            };
            if (!allowed)
                return;

            var draft = _draft;
            var remote = SelectedRemote;
            var pull = SelectedPullRequest;
            var client = _client;
            IsBusy = true;
            try
            {
                if (await RevalidateAsync(client, remote, pull, draft) == null)
                    return;

                var marker = $"<!-- sourcegit-review:{Guid.NewGuid():N} -->";
                draft.PendingMarker = marker;
                var body = string.IsNullOrWhiteSpace(draft.Body) ? marker : $"{draft.Body.Trim()}\n\n{marker}";
                var lines = draft.Inline.Select(line => new GitHubReviewSubmissionLine(
                    line.Anchor.Path, line.Anchor.Line, line.Anchor.Side, line.Body)).ToArray();
                var receipt = await client.SubmitReviewAsync(remote, pull.Number,
                    new GitHubReviewSubmission(draft.Head, decision, body, lines), CancellationToken.None);
                if (receipt.Id > 0 && !string.IsNullOrEmpty(receipt.State) && receipt.State != "PENDING")
                    CompleteSubmission(draft);
                else
                    ActionStatus = App.Text("GitHubReview.UnconfirmedReview");
            }
            catch (Exception error) when (IsGitHubReadError(error))
            {
                if (draft.PendingMarker != null && !IsDefiniteRejection(error))
                {
                    await ReconcileReviewAsync(client, remote, pull.Number, draft);
                }
                else
                {
                    draft.PendingMarker = null;
                    ActionStatus = GetWriteError(error);
                }
            }
            finally
            {
                IsBusy = false;
            }

            if (draft.PendingMarker == null && !draft.HasContent)
                await RefreshAsync();
        }

        public async Task CheckSubmissionAsync()
        {
            if (!CanCheckSubmission)
                return;

            var draft = _draft;
            IsBusy = true;
            try
            {
                await ReconcileReviewAsync(_client, SelectedRemote, SelectedPullRequest.Number, draft);
            }
            finally
            {
                IsBusy = false;
            }

            if (draft.PendingMarker == null)
                await RefreshAsync();
        }

        public async Task MergePullRequestAsync(GitHubPullRequest expectedPull, GitHubMergeMethod expectedMethod)
        {
            if (!CanMerge || !ReferenceEquals(SelectedPullRequest, expectedPull) || SelectedMergeMethod != expectedMethod)
                return;

            var pull = SelectedPullRequest;
            var remote = SelectedRemote;
            var client = _client;
            var snapshot = new GitHubReviewDraft(_reviewedPull.Head.Sha, _reviewedPull.Base.Sha);
            var requestSent = false;
            var merged = false;
            IsBusy = true;
            try
            {
                var current = await RevalidateAsync(client, remote, pull, snapshot);
                if (current == null)
                    return;

                await LoadMergeMethodsAsync(client, remote, current, CancellationToken.None);
                if (!MergeMethods.Contains(expectedMethod))
                {
                    ActionStatus = App.Text("GitHubReview.MergeUnavailable");
                    return;
                }

                SelectedMergeMethod = expectedMethod;
                requestSent = true;
                var receipt = await client.MergeAsync(remote, pull.Number,
                    new GitHubMergeSubmission(snapshot.Head, expectedMethod.Value), CancellationToken.None);
                merged = receipt.Merged;
                ActionStatus = merged ? App.Text("GitHubReview.Merged") : GitHubDetail(receipt.Message);
                if (!merged && string.IsNullOrEmpty(ActionStatus))
                    ActionStatus = App.Text("GitHubReview.MergeUnavailable");
            }
            catch (Exception error) when (IsGitHubReadError(error))
            {
                if (requestSent && !IsDefiniteRejection(error))
                {
                    var result = await CheckMergeResultAsync(client, remote, pull.Number);
                    merged = result?.IsMerged == true;
                    if (!merged)
                    {
                        MergeMethods = [];
                        SelectedMergeMethod = null;
                        MergeStatus = App.Text("GitHubReview.MergeUnconfirmed");
                    }
                    ActionStatus = merged ? App.Text("GitHubReview.Merged") : App.Text("GitHubReview.MergeUnconfirmed");
                }
                else
                {
                    if (requestSent)
                    {
                        MergeMethods = [];
                        SelectedMergeMethod = null;
                        MergeStatus = App.Text("GitHubReview.MergeUnavailable");
                    }

                    ActionStatus = GetWriteError(error);
                }
            }
            finally
            {
                IsBusy = false;
            }

            if (merged)
                await RefreshAsync();
        }

        private async Task<GitHubPullRequest> RevalidateAsync(
            GitHubReviewClient client, GitHubRepository remote, GitHubPullRequest selected, GitHubReviewDraft snapshot)
        {
            var current = await client.GetPullRequestAsync(remote, selected.Number, CancellationToken.None);
            if (current is { State: "open", IsMerged: false } && snapshot.Matches(current))
                return current;

            _reviewedPull = null;
            MergeMethods = [];
            SelectedMergeMethod = null;
            ActionStatus = App.Text("GitHubReview.PullRequestChanged");
            NotifyReviewState();
            return null;
        }

        private async Task ReconcileReviewAsync(GitHubReviewClient client, GitHubRepository remote, int number, GitHubReviewDraft draft)
        {
            try
            {
                var reviews = await client.ListReviewsAsync(remote, number, CancellationToken.None);
                if (reviews.Exists(review => review.Id > 0 && !string.IsNullOrEmpty(review.State) && review.State != "PENDING" &&
                    string.Equals(review.Author?.Login, _account.Login, StringComparison.OrdinalIgnoreCase) &&
                    review.Body?.Contains(draft.PendingMarker, StringComparison.Ordinal) == true))
                {
                    CompleteSubmission(draft);
                    return;
                }
            }
            catch (Exception error) when (IsGitHubReadError(error))
            {
                // A failed lookup cannot establish whether the review was submitted.
            }

            ActionStatus = App.Text("GitHubReview.UnconfirmedReview");
        }

        private static async Task<GitHubPullRequest> CheckMergeResultAsync(GitHubReviewClient client, GitHubRepository remote, int number)
        {
            try
            {
                return await client.GetPullRequestAsync(remote, number, CancellationToken.None);
            }
            catch (Exception error) when (IsGitHubReadError(error))
            {
                return null;
            }
        }

        private void CompleteSubmission(GitHubReviewDraft draft)
        {
            draft.PendingMarker = null;
            draft.Body = string.Empty;
            draft.Inline.Clear();
            NotifyDraft();
            ActionStatus = App.Text("GitHubReview.ReviewSubmitted");
        }

        private async Task LoadReviewThreadsAsync(GitHubReviewClient client, GitHubRepository remote, int number, CancellationToken token)
        {
            ThreadsStatus = App.Text("GitHubReview.LoadingThreads");
            try
            {
                var comments = await client.ListReviewCommentsAsync(remote, number, token);
                if (token.IsCancellationRequested)
                    return;

                Threads = comments.GroupBy(comment => comment.InReplyTo ?? comment.Id)
                    .Select(thread =>
                    {
                        var ordered = thread.OrderBy(comment => comment.InReplyTo.HasValue).ThenBy(comment => comment.Id).ToArray();
                        return new GitHubReviewThread(ordered[0].Location, ordered);
                    }).ToList();
                ThreadsStatus = Threads.Count == 0 ? App.Text("GitHubReview.NoThreads") : string.Empty;
            }
            catch (Exception error) when (IsGitHubReadError(error))
            {
                if (!token.IsCancellationRequested)
                    ThreadsStatus = GetReadError(error);
            }
        }

        private async Task LoadMergeMethodsAsync(GitHubReviewClient client, GitHubRepository remote, GitHubPullRequest current, CancellationToken token)
        {
            var previous = SelectedMergeMethod;
            MergeMethods = [];
            SelectedMergeMethod = null;
            if (current.Mergeable != true || current.IsDraft || current.State != "open" ||
                current.MergeState is not ("clean" or "unstable" or "has_hooks") ||
                string.IsNullOrEmpty(current.Head?.Sha) || string.IsNullOrEmpty(current.Base?.Sha) ||
                string.IsNullOrEmpty(current.Base.Ref))
            {
                MergeStatus = App.Text("GitHubReview.MergeBlocked", current.MergeState ?? "unknown");
                return;
            }

            MergeStatus = App.Text("GitHubReview.LoadingMergeMethods");
            try
            {
                var settingsTask = client.GetMergeSettingsAsync(remote, token);
                var rulesTask = client.GetBranchRulesAsync(remote, current.Base.Ref, token);
                await Task.WhenAll(settingsTask, rulesTask);
                if (token.IsCancellationRequested)
                    return;

                var settings = await settingsTask;
                var rules = await rulesTask;
                if (settings.Permissions?.Push != true)
                {
                    MergeStatus = App.Text("GitHubReview.MergeNoPermission");
                    return;
                }

                if (rules.Exists(rule => rule.Type == "merge_queue"))
                {
                    MergeStatus = App.Text("GitHubReview.MergeQueue");
                    return;
                }

                var methods = new List<GitHubMergeMethod>();
                if (settings.Merge)
                    methods.Add(new("merge", App.Text("GitHubReview.MergeCommit")));
                if (settings.Squash)
                    methods.Add(new("squash", App.Text("GitHubReview.SquashMerge")));
                if (settings.Rebase)
                    methods.Add(new("rebase", App.Text("GitHubReview.RebaseMerge")));

                foreach (var rule in rules.Where(rule => rule.Type == "pull_request"))
                {
                    if (rule.Parameters?.AllowedMergeMethods is { Count: > 0 } allowed)
                        methods.RemoveAll(method => !allowed.Contains(method.Value, StringComparer.OrdinalIgnoreCase));
                }

                MergeMethods = methods;
                SelectedMergeMethod = methods.Contains(previous) ? previous : methods.FirstOrDefault();
                MergeStatus = methods.Count == 0 ? App.Text("GitHubReview.MergeUnavailable") : string.Empty;
            }
            catch (Exception error) when (IsGitHubReadError(error))
            {
                if (!token.IsCancellationRequested)
                    MergeStatus = GetReadError(error);
            }
        }

        private void ResetReviewSelection()
        {
            _reviewedPull = null;
            MergeMethods = [];
            SelectedMergeMethod = null;
            MergeStatus = string.Empty;
            Threads = [];
            ThreadsStatus = string.Empty;
            SelectDraft();
        }

        private bool TryGetDraftKey(out (string Repo, int Number, string Login) key)
        {
            key = default;
            if (_account == null || SelectedRemote == null || SelectedPullRequest == null)
                return false;

            key = ($"{SelectedRemote.Owner}/{SelectedRemote.Name}".ToLowerInvariant(), SelectedPullRequest.Number,
                _account.Login.ToLowerInvariant());
            return true;
        }

        private void SelectDraft()
        {
            _draft = null;
            if (TryGetDraftKey(out var key))
            {
                if (!_drafts.TryGetValue(key, out _draft) || (!_draft.HasContent && !_draft.Matches(SelectedPullRequest)))
                    _drafts[key] = _draft = new GitHubReviewDraft(SelectedPullRequest.Head?.Sha, SelectedPullRequest.Base?.Sha);
            }

            NotifyDraft();
        }

        private void NotifyDraft()
        {
            OnPropertyChanged(nameof(ReviewBody));
            OnPropertyChanged(nameof(InlineDrafts));
            OnPropertyChanged(nameof(InlineAnchor));
            OnPropertyChanged(nameof(InlineBody));
            OnPropertyChanged(nameof(HasInlineAnchor));
            NotifyReviewState();
        }

        private void NotifyAccount()
        {
            OnPropertyChanged(nameof(IsConnected));
            OnPropertyChanged(nameof(AccountLabel));
            NotifyReviewState();
        }

        private void NotifyReviewState()
        {
            OnPropertyChanged(nameof(CanEditDraft));
            OnPropertyChanged(nameof(CanAddInline));
            OnPropertyChanged(nameof(CanDiscardDraft));
            OnPropertyChanged(nameof(CanCheckSubmission));
            OnPropertyChanged(nameof(HasUnconfirmedSubmission));
            OnPropertyChanged(nameof(CanComment));
            OnPropertyChanged(nameof(CanApprove));
            OnPropertyChanged(nameof(CanRequestChanges));
            OnPropertyChanged(nameof(CanMerge));
            OnPropertyChanged(nameof(DraftNotice));
        }

        private static bool IsDefiniteRejection(Exception error) =>
            error is HttpRequestException { StatusCode: { } status } &&
            (int)status is >= 400 and < 500 && status != HttpStatusCode.RequestTimeout;

        private static string GitHubDetail(string value) =>
            string.IsNullOrWhiteSpace(value) ? string.Empty : value[..Math.Min(300, value.Length)];

        private static string GetWriteError(Exception error)
        {
            if (error is Services.GitHubReviewRequestException { Detail: { Length: > 0 } detail, StatusCode: { } status })
                return App.Text("GitHubReview.ActionRejected", (int)status, GitHubDetail(detail));

            return GetReadError(error);
        }

        private readonly Services.GitHubReviewClient _anonymousClient;
        private Services.GitHubReviewClient _client;
        private Models.GitHubPullRequestAuthor _account;
        private Models.GitHubPullRequest _reviewedPull;
        private GitHubReviewDraft _draft;
        private readonly Dictionary<(string Repo, int Number, string Login), GitHubReviewDraft> _drafts = [];
        private bool _isBusy;
        private string _actionStatus = string.Empty;
        private string _threadsStatus = string.Empty;
        private string _mergeStatus = string.Empty;
        private List<GitHubReviewThread> _threads = [];
        private List<GitHubMergeMethod> _mergeMethods = [];
        private GitHubMergeMethod _selectedMergeMethod;
    }
}
