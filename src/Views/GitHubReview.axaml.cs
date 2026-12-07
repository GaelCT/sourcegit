using System;
using System.Threading.Tasks;

using Avalonia.Controls;
using Avalonia.Interactivity;

namespace SourceGit.Views
{
    public partial class GitHubReview : ChromelessWindow
    {
        public GitHubReview()
        {
            InitializeComponent();
            ReviewDiff.LineMenuOpening += OnDiffLineMenuOpening;
        }

        protected override async void OnOpened(EventArgs e)
        {
            base.OnOpened(e);
            if (DataContext is ViewModels.GitHubReview review)
                await review.RefreshAsync();
        }

        protected override void OnClosing(WindowClosingEventArgs e)
        {
            if (DataContext is ViewModels.GitHubReview { IsBusy: true })
                e.Cancel = true;

            base.OnClosing(e);
        }

        protected override void OnClosed(EventArgs e)
        {
            if (DataContext is ViewModels.GitHubReview review)
                review.CancelRequests();
            TokenInput.Text = null;
            base.OnClosed(e);
        }

        private async void OnRefresh(object sender, RoutedEventArgs e)
        {
            if (DataContext is ViewModels.GitHubReview review)
                await review.RefreshAsync();
        }

        private void OnOpenPullRequest(object sender, RoutedEventArgs e)
        {
            if (DataContext is ViewModels.GitHubReview review)
                review.OpenPullRequest();
        }

        private void OnOpenCheck(object sender, RoutedEventArgs e)
        {
            if (sender is Control { DataContext: Models.GitHubCheckRun { Link: { } link } })
                Native.OS.OpenBrowser(link.AbsoluteUri);
        }

        private void OnToggleConnection(object sender, RoutedEventArgs e)
        {
            ConnectionPanel.IsVisible = !ConnectionPanel.IsVisible;
            if (ConnectionPanel.IsVisible)
            {
                if (DataContext is ViewModels.GitHubReview { IsConnected: false })
                    TokenInput.Focus();
            }
            else
            {
                TokenInput.Text = null;
            }
        }

        private async void OnConnect(object sender, RoutedEventArgs e)
        {
            if (DataContext is ViewModels.GitHubReview review)
            {
                var token = TokenInput.Text;
                TokenInput.Text = null;
                if (await review.ConnectAsync(token))
                    ConnectionPanel.IsVisible = false;
            }
        }

        private async void OnDisconnect(object sender, RoutedEventArgs e)
        {
            if (DataContext is ViewModels.GitHubReview review)
                await review.DisconnectAsync();
        }

        private void OnOpenTokenSettings(object sender, RoutedEventArgs e)
        {
            Native.OS.OpenBrowser("https://github.com/settings/personal-access-tokens/new");
        }

        private void OnDiffLineMenuOpening(ContextMenu menu, ViewModels.TextDiffContext diff, Models.TextDiffLine line)
        {
            if (DataContext is not ViewModels.GitHubReview { CanEditDraft: true } review ||
                line.Type is not (Models.TextDiffLineType.Normal or Models.TextDiffLineType.Added or Models.TextDiffLineType.Deleted))
                return;

            var action = new MenuItem { Header = App.Text("GitHubReview.DraftLine") };
            action.Click += (_, _) =>
            {
                review.StartInlineDraft(diff, line);
                DetailTabs.SelectedIndex = 1;
            };
            menu.Items.Add(action);
        }

        private void OnAddInline(object sender, RoutedEventArgs e)
        {
            if (DataContext is ViewModels.GitHubReview review)
                review.AddInlineDraft();
        }

        private void OnCancelInline(object sender, RoutedEventArgs e)
        {
            if (DataContext is ViewModels.GitHubReview review)
                review.CancelInlineDraft();
        }

        private void OnRemoveInline(object sender, RoutedEventArgs e)
        {
            if (DataContext is ViewModels.GitHubReview review && sender is Control { DataContext: Models.GitHubInlineDraft line })
                review.RemoveInlineDraft(line);
        }

        private async void OnDiscardDraft(object sender, RoutedEventArgs e)
        {
            if (DataContext is ViewModels.GitHubReview { SelectedPullRequest: { } pull } review &&
                await ConfirmAsync(App.Text("GitHubReview.ConfirmDiscard", pull.Number)) &&
                ReferenceEquals(review.SelectedPullRequest, pull))
                review.DiscardDraft();
        }

        private async void OnSubmitReview(object sender, RoutedEventArgs e)
        {
            if (DataContext is ViewModels.GitHubReview { SelectedPullRequest: { } pull } review &&
                sender is Button { Tag: string decision, Content: string label } &&
                await ConfirmAsync(App.Text("GitHubReview.ConfirmReview", label, pull.Number)) &&
                ReferenceEquals(review.SelectedPullRequest, pull))
                await review.SubmitReviewAsync(decision);
        }

        private async void OnCheckSubmission(object sender, RoutedEventArgs e)
        {
            if (DataContext is ViewModels.GitHubReview review)
                await review.CheckSubmissionAsync();
        }

        private async void OnMerge(object sender, RoutedEventArgs e)
        {
            if (DataContext is ViewModels.GitHubReview { SelectedPullRequest: { } pull, SelectedMergeMethod: { } method } review &&
                await ConfirmAsync(App.Text("GitHubReview.ConfirmMerge", pull.Number, pull.Base?.Ref, method.Label)))
                await review.MergePullRequestAsync(pull, method);
        }

        private Task<bool> ConfirmAsync(string message)
        {
            var dialog = new Confirm();
            dialog.SetData(message, Models.ConfirmButtonType.OkCancel);
            return dialog.ShowDialog<bool>(this);
        }
    }
}
