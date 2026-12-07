using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

using CommunityToolkit.Mvvm.ComponentModel;

namespace SourceGit.ViewModels
{
    public partial class GitHubReview : ObservableObject
    {
        public IReadOnlyList<Models.GitHubRepository> Remotes { get; }

        public Models.GitHubRepository SelectedRemote
        {
            get => _selectedRemote;
            set
            {
                if (SetProperty(ref _selectedRemote, value))
                    _ = RefreshAsync();
            }
        }

        public List<Models.GitHubPullRequest> PullRequests
        {
            get => _pullRequests;
            private set => SetProperty(ref _pullRequests, value);
        }

        public Models.GitHubPullRequest SelectedPullRequest
        {
            get => _selectedPullRequest;
            set
            {
                if (SetProperty(ref _selectedPullRequest, value))
                {
                    OnPropertyChanged(nameof(HasPullRequest));
                    OnPropertyChanged(nameof(ChecksHeading));
                    _ = LoadSelectionAsync();
                }
            }
        }

        public bool HasPullRequest => SelectedPullRequest != null;

        public string ChecksHeading
        {
            get
            {
                var sha = SelectedPullRequest?.Head?.Sha;
                return string.IsNullOrEmpty(sha)
                    ? App.Text("GitHubReview.Checks")
                    : App.Text("GitHubReview.ChecksForCommit", sha[..Math.Min(8, sha.Length)]);
            }
        }

        public List<Models.GitHubPullRequestFile> Files
        {
            get => _files;
            private set => SetProperty(ref _files, value);
        }

        public Models.GitHubPullRequestFile SelectedFile
        {
            get => _selectedFile;
            set
            {
                if (!SetProperty(ref _selectedFile, value))
                    return;

                var patch = Commands.Diff.ParseTextPatch(value?.Patch);
                if (patch == null || SelectedPullRequest == null ||
                    patch.AddedLines != value.Additions || patch.DeletedLines != value.Deletions)
                {
                    Diff = null;
                }
                else
                {
                    var change = new Models.Change { Path = value.Path, OriginalPath = value.PreviousPath ?? string.Empty };
                    var option = new Models.DiffOption(SelectedPullRequest.Base?.Sha, SelectedPullRequest.Head?.Sha, change);
                    Diff = new CombinedTextDiff(option, patch);
                }

                OnPropertyChanged(nameof(IsPatchUnavailable));
            }
        }

        public TextDiffContext Diff
        {
            get => _diff;
            private set => SetProperty(ref _diff, value);
        }

        public bool IsPatchUnavailable => SelectedFile != null && Diff == null;

        public List<Models.GitHubCheckRun> Checks
        {
            get => _checks;
            private set => SetProperty(ref _checks, value);
        }

        public string PullRequestsStatus
        {
            get => _pullRequestsStatus;
            private set => SetProperty(ref _pullRequestsStatus, value);
        }

        public string FilesStatus
        {
            get => _filesStatus;
            private set => SetProperty(ref _filesStatus, value);
        }

        public string ChecksStatus
        {
            get => _checksStatus;
            private set => SetProperty(ref _checksStatus, value);
        }

        public GitHubReview(IEnumerable<Models.Remote> remotes)
            : this(remotes, Services.GitHubReviewClient.Default)
        {
        }

        internal GitHubReview(IEnumerable<Models.Remote> remotes, Services.GitHubReviewClient client)
        {
            _anonymousClient = client;
            _client = client;
            Remotes = remotes.Select(Models.GitHubRepository.FromRemote).OfType<Models.GitHubRepository>().ToList();
            _selectedRemote = Remotes.FirstOrDefault(remote => remote.RemoteName == "origin") ?? Remotes.FirstOrDefault();
        }

        public async Task RefreshAsync()
        {
            if (IsBusy)
                return;

            _listRequest?.Cancel();
            _selectionRequest?.Cancel();

            var remote = SelectedRemote;
            var numberToKeep = Equals(remote, _listedRemote) ? SelectedPullRequest?.Number : null;
            _listedRemote = remote;
            SelectedPullRequest = null;
            PullRequests = [];
            PullRequestsStatus = App.Text("GitHubReview.LoadingPullRequests");

            if (remote == null)
                return;

            using var request = new CancellationTokenSource();
            _listRequest = request;
            try
            {
                var pulls = await _client.ListOpenPullRequestsAsync(remote, request.Token);
                if (request.IsCancellationRequested)
                    return;

                PullRequests = pulls;
                SelectedPullRequest = pulls.Find(pr => pr.Number == numberToKeep) ?? pulls.FirstOrDefault();
                PullRequestsStatus = pulls.Count == 0 ? App.Text("GitHubReview.NoPullRequests") : string.Empty;
            }
            catch (Exception error) when (IsGitHubReadError(error))
            {
                if (!request.IsCancellationRequested)
                    PullRequestsStatus = GetReadError(error);
            }
            finally
            {
                if (ReferenceEquals(_listRequest, request))
                    _listRequest = null;
            }
        }

        public void OpenPullRequest()
        {
            if (SelectedRemote != null && SelectedPullRequest != null)
                Native.OS.OpenBrowser(SelectedRemote.GetPullRequestUrl(SelectedPullRequest.Number));
        }

        public void CancelRequests()
        {
            _listRequest?.Cancel();
            _selectionRequest?.Cancel();
        }

        private async Task LoadSelectionAsync()
        {
            _selectionRequest?.Cancel();
            ResetReviewSelection();

            SelectedFile = null;
            Files = [];
            Checks = [];
            FilesStatus = string.Empty;
            ChecksStatus = string.Empty;

            var remote = SelectedRemote;
            var pull = SelectedPullRequest;
            if (remote == null || pull == null)
                return;

            FilesStatus = App.Text("GitHubReview.LoadingFiles");
            ChecksStatus = App.Text("GitHubReview.LoadingChecks");
            using var request = new CancellationTokenSource();
            _selectionRequest = request;
            var client = _client;
            try
            {
                await Task.WhenAll(LoadFilesAsync(client, remote, pull, request.Token),
                    LoadChecksAsync(client, remote, pull, request.Token),
                    LoadReviewThreadsAsync(client, remote, pull.Number, request.Token));
            }
            finally
            {
                if (ReferenceEquals(_selectionRequest, request))
                    _selectionRequest = null;
            }
        }

        private async Task LoadFilesAsync(Services.GitHubReviewClient client, Models.GitHubRepository remote, Models.GitHubPullRequest pull, CancellationToken token)
        {
            try
            {
                var files = await client.ListFilesAsync(remote, pull.Number, token);
                var current = await client.GetPullRequestAsync(remote, pull.Number, token);
                if (token.IsCancellationRequested)
                    return;

                if (!string.Equals(current.Head?.Sha, pull.Head?.Sha, StringComparison.Ordinal) ||
                    !string.Equals(current.Base?.Sha, pull.Base?.Sha, StringComparison.Ordinal))
                {
                    FilesStatus = App.Text("GitHubReview.PullRequestChanged");
                    return;
                }

                Files = files;
                SelectedFile = files.FirstOrDefault();
                FilesStatus = files.Count switch
                {
                    0 => App.Text("GitHubReview.NoFiles"),
                    >= Services.GitHubReviewClient.PullRequestFileLimit => App.Text("GitHubReview.FileLimit"),
                    _ => string.Empty,
                };
                _reviewedPull = current;
                NotifyReviewState();
                if (IsConnected)
                    await LoadMergeMethodsAsync(client, remote, current, token);
            }
            catch (Exception error) when (IsGitHubReadError(error))
            {
                if (!token.IsCancellationRequested)
                    FilesStatus = GetReadError(error);
            }
        }

        private async Task LoadChecksAsync(Services.GitHubReviewClient client, Models.GitHubRepository remote, Models.GitHubPullRequest pull, CancellationToken token)
        {
            if (string.IsNullOrEmpty(pull.Head?.Sha))
            {
                ChecksStatus = App.Text("GitHubReview.NoHead");
                return;
            }

            try
            {
                var checks = await client.ListCheckRunsAsync(remote, pull.Head.Sha, token);
                if (token.IsCancellationRequested)
                    return;

                Checks = checks;
                ChecksStatus = checks.Count == 0 ? App.Text("GitHubReview.NoChecks") : string.Empty;
            }
            catch (Exception error) when (IsGitHubReadError(error))
            {
                if (!token.IsCancellationRequested)
                    ChecksStatus = GetReadError(error);
            }
        }

        private static bool IsGitHubReadError(Exception error)
        {
            return error is HttpRequestException or JsonException or OperationCanceledException;
        }

        private static string GetReadError(Exception error)
        {
            return error switch
            {
                Services.GitHubReviewRequestException { RateLimited: true } or
                HttpRequestException { StatusCode: HttpStatusCode.TooManyRequests } =>
                    App.Text("GitHubReview.RateLimited"),
                HttpRequestException { StatusCode: HttpStatusCode.Unauthorized } =>
                    App.Text("GitHubReview.InvalidToken"),
                HttpRequestException { StatusCode: HttpStatusCode.NotFound or HttpStatusCode.Forbidden } =>
                    App.Text("GitHubReview.Unavailable"),
                HttpRequestException { StatusCode: { } status } =>
                    App.Text("GitHubReview.HttpError", (int)status),
                OperationCanceledException => App.Text("GitHubReview.TimedOut"),
                _ => App.Text("GitHubReview.ReadError"),
            };
        }

        private Models.GitHubRepository _selectedRemote;
        private Models.GitHubRepository _listedRemote;
        private Models.GitHubPullRequest _selectedPullRequest;
        private Models.GitHubPullRequestFile _selectedFile;
        private TextDiffContext _diff;
        private List<Models.GitHubPullRequest> _pullRequests = [];
        private List<Models.GitHubPullRequestFile> _files = [];
        private List<Models.GitHubCheckRun> _checks = [];
        private string _pullRequestsStatus = string.Empty;
        private string _filesStatus = string.Empty;
        private string _checksStatus = string.Empty;
        private CancellationTokenSource _listRequest;
        private CancellationTokenSource _selectionRequest;
    }
}
