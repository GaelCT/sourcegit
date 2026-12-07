using System;
using Avalonia.Interactivity;

namespace SourceGit.Views
{
    public partial class MergeConflictCustom : ChromelessWindow
    {
        public MergeConflictCustom()
        {
            CloseOnESC = true;
            InitializeComponent();
        }

        public void SetInitialText(string value) => ResolutionEditor.Text = value;

        protected override void OnOpened(EventArgs e)
        {
            base.OnOpened(e);
            ResolutionEditor.Focus();
        }

        private void OnApply(object sender, RoutedEventArgs e) => Close(ResolutionEditor.Text);

        private void OnCancel(object sender, RoutedEventArgs e) => Close();
    }
}
