using System;

using Avalonia.Controls;
using Avalonia.Interactivity;

namespace SourceGit.Views
{
    public partial class GitHubReview : ChromelessWindow
    {
        public GitHubReview()
        {
            InitializeComponent();
        }

        protected override async void OnOpened(EventArgs e)
        {
            base.OnOpened(e);
            if (DataContext is ViewModels.GitHubReview review)
                await review.RefreshAsync();
        }

        protected override void OnClosed(EventArgs e)
        {
            if (DataContext is ViewModels.GitHubReview review)
                review.CancelRequests();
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
    }
}
