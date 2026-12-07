using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

using Avalonia;
using CommunityToolkit.Mvvm.ComponentModel;

namespace SourceGit.ViewModels
{
    public class MergeConflictEditor : ObservableObject
    {
        public string FilePath { get; }
        public object Mine { get; }
        public object Theirs { get; }

        public string Error
        {
            get => _error;
            private set => SetProperty(ref _error, value);
        }

        public List<Models.ConflictLine> OursLines
        {
            get => _oursLines;
            private set => SetProperty(ref _oursLines, value);
        }

        public List<Models.ConflictLine> TheirsLines
        {
            get => _theirsLines;
            private set => SetProperty(ref _theirsLines, value);
        }

        public List<Models.ConflictLine> ResultLines
        {
            get => _resultLines;
            private set => SetProperty(ref _resultLines, value);
        }

        public int MaxLineNumber
        {
            get => _maxLineNumber;
            private set => SetProperty(ref _maxLineNumber, value);
        }

        public int UnsolvedCount
        {
            get => _unsolvedCount;
            private set => SetProperty(ref _unsolvedCount, value);
        }

        public Vector ScrollOffset
        {
            get => _scrollOffset;
            set => SetProperty(ref _scrollOffset, value);
        }

        public Models.ConflictSelectedChunk SelectedChunk
        {
            get => _selectedChunk;
            set => SetProperty(ref _selectedChunk, value);
        }

        public IReadOnlyList<Models.ConflictRegion> ConflictRegions => _document?.Regions ?? [];

        public bool IsLoading
        {
            get => _isLoading;
            private set => SetProperty(ref _isLoading, value);
        }

        public bool IsBusy
        {
            get => _isBusy;
            private set
            {
                if (SetProperty(ref _isBusy, value))
                    NotifyActions();
            }
        }

        public bool IsEditingResult
        {
            get => _isEditingResult;
            private set
            {
                if (SetProperty(ref _isEditingResult, value))
                    NotifyActions();
            }
        }

        public bool CanSave => !IsBusy && !IsLoading && _document != null && UnsolvedCount == 0;
        public bool CanStartEditing => CanSave && !IsEditingResult;
        public bool HasChanges => _document != null && UnsolvedCount != ConflictRegions.Count;
        public bool ShowConflictResult => !IsEditingResult;

        public bool ShowOriginals
        {
            get => _showOriginals;
            set
            {
                if (SetProperty(ref _showOriginals, value))
                    SelectedChunk = null;
            }
        }

        public string BaseText => _baseVersion ?? (_document == null ? string.Empty : App.Text("MergeConflictEditor.NoBase"));
        public string MineText => _mineVersion ?? string.Empty;
        public string TheirsText => _theirsVersion ?? string.Empty;
        public string ResultText { get; set; } = string.Empty;

        public MergeConflictEditor(Repository repo, Models.Commit head, string filePath)
        {
            _repo = repo;
            FilePath = filePath;
            _fullPath = Path.Combine(repo.FullPath, filePath);
            _git = new Commands.ConflictFile(repo.FullPath, filePath);

            (Mine, Theirs) = repo.InProgressContext switch
            {
                CherryPickInProgress cherryPick => (head, cherryPick.Head),
                RebaseInProgress rebase => (rebase.Onto, rebase.StoppedAt),
                AmInProgress => (head, (object)"Patch"),
                RevertInProgress revert => (head, revert.Head),
                MergeInProgress merge => (head, merge.Source),
                _ => (head, (object)"Stash or Patch"),
            };
        }

        public async Task LoadAsync()
        {
            if (_loadStarted)
                return;
            _loadStarted = true;

            try
            {
                var index = _git.ReadIndexAsync();
                var attributes = _git.ReadAttributesAsync();
                var file = ReadWorkingFileAsync();
                await Task.WhenAll(index, attributes, file);

                _index = await index;
                _attributes = await attributes;
                _expectedBytes = await file;
                if (_attributes.Binary || _index.Any(entry => entry.Mode is not ("100644" or "100755")) ||
                    !_index.Exists(entry => entry.Stage == 2) || !_index.Exists(entry => entry.Stage == 3))
                {
                    Error = App.Text("MergeConflictEditor.UnsupportedFile");
                    return;
                }

                var parsed = new Models.MergeConflictDocument(_expectedBytes, _attributes.WorkingTreeEncoding, _attributes.MarkerSize);
                if (parsed.Regions.Count == 0)
                {
                    Error = App.Text("MergeConflictEditor.NoMarkers");
                    return;
                }

                var baseTask = ReadVersionAsync(1);
                var mineTask = ReadVersionAsync(2);
                var theirsTask = ReadVersionAsync(3);
                await Task.WhenAll(baseTask, mineTask, theirsTask);
                var baseBytes = await baseTask;
                var mineBytes = await mineTask;
                var theirsBytes = await theirsTask;
                _baseVersion = baseBytes == null ? null : Models.MergeConflictDocument.DecodeVersion(baseBytes);
                _mineVersion = Models.MergeConflictDocument.DecodeVersion(mineBytes);
                _theirsVersion = Models.MergeConflictDocument.DecodeVersion(theirsBytes);
                parsed.RestoreSharedUtf8Preamble(mineBytes, theirsBytes);
                _document = parsed;
                OnPropertyChanged(nameof(BaseText));
                OnPropertyChanged(nameof(MineText));
                OnPropertyChanged(nameof(TheirsText));
                RefreshDisplayData();
            }
            catch (Exception error) when (IsFileError(error))
            {
                Error = App.Text("MergeConflictEditor.LoadFailed", error.Message);
            }
            finally
            {
                IsLoading = false;
                NotifyActions();
            }
        }

        public Models.ConflictLineState GetLineState(int line) =>
            line >= 0 && line < _lineStates.Count ? _lineStates[line] : Models.ConflictLineState.Normal;

        public void Resolve(object param)
        {
            if (SelectedChunk == null || param is not Models.ConflictResolution choice ||
                choice == Models.ConflictResolution.Custom || !CanResolve(SelectedChunk.ConflictIndex))
                return;

            var region = _document.Regions[SelectedChunk.ConflictIndex];
            if (region.IsResolved == (choice != Models.ConflictResolution.None))
                return;

            region.ResolutionType = choice;
            region.IsResolved = choice != Models.ConflictResolution.None;
            RefreshDisplayData();
        }

        public string GetCustomTemplate(int index) =>
            CanResolve(index) ? _document.GetCustomTemplate(_document.Regions[index]) : string.Empty;

        public void ResolveCustom(int index, string text)
        {
            if (!CanResolve(index))
                return;

            var region = _document.Regions[index];
            region.CustomContent = text;
            region.ResolutionType = Models.ConflictResolution.Custom;
            region.IsResolved = true;
            RefreshDisplayData();
        }

        public bool StartEditingResult()
        {
            if (!CanStartEditing)
                return false;

            ResultText = _document.BuildResult(_mineVersion, _theirsVersion);
            SelectedChunk = null;
            IsEditingResult = true;
            return true;
        }

        public void ResetResultEditing()
        {
            if (IsBusy)
                return;

            ResultText = string.Empty;
            IsEditingResult = false;
        }

        public async Task<bool> SaveAndStageAsync()
        {
            if (!CanSave)
                return false;

            IsBusy = true;
            await SaveGate.WaitAsync();
            var written = false;
            try
            {
                var text = IsEditingResult ? _document.NormalizeEditedResult(ResultText)
                    : _document.BuildResult(_mineVersion, _theirsVersion);
                if (_document.HasOriginalMarkers(text))
                {
                    Error = App.Text("MergeConflictEditor.ResultHasMarkers");
                    return false;
                }

                var result = _document.Encode(text);
                if (!await IsUnchangedAsync())
                    return false;

                if (!result.AsSpan().SequenceEqual(_expectedBytes))
                {
                    if (!await ReplaceWorkingFileAsync(result))
                        return false;
                    _expectedBytes = result;
                }

                written = true;
                if (!await IsUnchangedAsync())
                    return false;

                await _git.StageAsync();
                _repo.MarkWorkingCopyDirtyManually();
                return true;
            }
            catch (Exception error) when (IsFileError(error))
            {
                Error = App.Text(written ? "MergeConflictEditor.StageFailed" : "MergeConflictEditor.SaveFailed", error.Message);
                return false;
            }
            finally
            {
                SaveGate.Release();
                IsBusy = false;
            }
        }

        public async Task<bool> OpenExternalAsync()
        {
            if (IsBusy)
                return false;

            IsBusy = true;
            try
            {
                return await new Commands.MergeTool(_repo.FullPath, FilePath).OpenAsync();
            }
            catch (Exception error) when (IsFileError(error))
            {
                Error = error.Message;
                return false;
            }
            finally
            {
                IsBusy = false;
            }
        }

        public void ClearErrorMessage() => Error = string.Empty;

        private bool CanResolve(int index) => !IsBusy && !IsEditingResult && _document != null &&
            index >= 0 && index < _document.Regions.Count;

        private async Task<byte[]> ReadWorkingFileAsync()
        {
            var attributes = File.GetAttributes(_fullPath);
            if ((attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
                throw new IOException(App.Text("MergeConflictEditor.UnsupportedFile"));

            return await File.ReadAllBytesAsync(_fullPath);
        }

        private async Task<byte[]> ReadVersionAsync(int stage)
        {
            var entry = _index.Find(item => item.Stage == stage);
            return entry == null ? null : await _git.ReadBlobAsync(entry);
        }

        private async Task<bool> IsUnchangedAsync()
        {
            var index = await _git.ReadIndexAsync();
            var attributes = await _git.ReadAttributesAsync();
            if (!_index.SequenceEqual(index) || attributes != _attributes || !File.Exists(_fullPath) ||
                !(await ReadWorkingFileAsync()).AsSpan().SequenceEqual(_expectedBytes))
            {
                Error = App.Text("MergeConflictEditor.FileChanged");
                return false;
            }
            return true;
        }

        private async Task<bool> ReplaceWorkingFileAsync(byte[] bytes)
        {
            var directory = Path.GetDirectoryName(_fullPath)!;
            var temporary = Path.Combine(directory, $".sourcegit-merge-{Guid.NewGuid():N}");
            try
            {
                await using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, true))
                    await output.WriteAsync(bytes);

                if (!await IsUnchangedAsync())
                    return false;

                if (OperatingSystem.IsWindows())
                {
                    File.Replace(temporary, _fullPath, null);
                }
                else
                {
                    File.SetUnixFileMode(temporary, File.GetUnixFileMode(_fullPath));
                    File.Move(temporary, _fullPath, true);
                }

                return true;
            }
            finally
            {
                File.Delete(temporary);
            }
        }

        private void RefreshDisplayData()
        {
            var ours = new List<Models.ConflictLine>();
            var theirs = new List<Models.ConflictLine>();
            var result = new List<Models.ConflictLine>();
            _lineStates.Clear();
            var oursNumber = 1;
            var theirsNumber = 1;
            var resultNumber = 1;
            var offset = 0;
            var unresolved = 0;

            foreach (var region in _document.Regions)
            {
                AddCommonUntil(region.StartLineInOriginal);
                var length = region.EndLineInOriginal - region.StartLineInOriginal + 1;
                var chosen = region.IsResolved ? _document.GetResolution(region) : [];
                var height = Math.Max(length, chosen.Count);
                region.StartLineInPreview = result.Count;
                region.EndLineInPreview = result.Count + height - 1;

                for (var row = 0; row < height; row++)
                {
                    var source = region.StartLineInOriginal + row;
                    var oursLine = source > region.StartLineInOriginal && source < region.OursEnd;
                    var theirsLine = source > region.SeparatorLine && source < region.EndLineInOriginal;
                    ours.Add(oursLine ? new(Models.ConflictLineType.Ours, _document.Lines[source].Text, oursNumber++) : new());
                    theirs.Add(theirsLine ? new(Models.ConflictLineType.Theirs, _document.Lines[source].Text, theirsNumber++) : new());

                    if (region.IsResolved)
                    {
                        result.Add(row < chosen.Count ? new(chosen[row].Side, chosen[row].Line.Text, resultNumber++) : new());
                        _lineStates.Add(row == 0 ? Models.ConflictLineState.ResolvedBlockStart
                            : row == height - 1 ? Models.ConflictLineState.ResolvedBlockEnd : Models.ConflictLineState.ResolvedBlock);
                    }
                    else
                    {
                        result.Add(oursLine ? new(Models.ConflictLineType.Ours, _document.Lines[source].Text, resultNumber++)
                            : theirsLine ? new(Models.ConflictLineType.Theirs, _document.Lines[source].Text, resultNumber++)
                            : new(Models.ConflictLineType.Marker, _document.Lines[source].Text));
                        _lineStates.Add(row == 0 ? Models.ConflictLineState.ConflictBlockStart
                            : row == height - 1 ? Models.ConflictLineState.ConflictBlockEnd : Models.ConflictLineState.ConflictBlock);
                    }
                }
                if (!region.IsResolved)
                    unresolved++;
                offset = region.EndLineInOriginal + 1;
            }
            AddCommonUntil(_document.Lines.Count);

            SelectedChunk = null;
            OursLines = ours;
            TheirsLines = theirs;
            ResultLines = result;
            MaxLineNumber = Math.Max(resultNumber, Math.Max(oursNumber, theirsNumber));
            UnsolvedCount = unresolved;
            NotifyActions();

            void AddCommonUntil(int end)
            {
                for (; offset < end; offset++)
                {
                    var text = _document.Lines[offset].Text;
                    ours.Add(new(Models.ConflictLineType.Common, text, oursNumber++));
                    theirs.Add(new(Models.ConflictLineType.Common, text, theirsNumber++));
                    result.Add(new(Models.ConflictLineType.Common, text, resultNumber++));
                    _lineStates.Add(Models.ConflictLineState.Normal);
                }
            }
        }

        private void NotifyActions()
        {
            OnPropertyChanged(nameof(CanSave));
            OnPropertyChanged(nameof(CanStartEditing));
            OnPropertyChanged(nameof(ShowConflictResult));
        }

        private static bool IsFileError(Exception error) =>
            error is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException or
                Win32Exception or NotSupportedException;

        private static readonly SemaphoreSlim SaveGate = new(1, 1);

        private readonly Repository _repo;
        private readonly string _fullPath;
        private readonly Commands.ConflictFile _git;
        private List<Commands.ConflictFile.IndexEntry> _index;
        private Commands.ConflictFile.Attributes _attributes;
        private Models.MergeConflictDocument _document;
        private byte[] _expectedBytes;
        private string _baseVersion;
        private string _mineVersion;
        private string _theirsVersion;
        private bool _loadStarted;
        private bool _isLoading = true;
        private bool _isBusy;
        private bool _isEditingResult;
        private bool _showOriginals;
        private int _unsolvedCount;
        private int _maxLineNumber;
        private List<Models.ConflictLine> _oursLines = [];
        private List<Models.ConflictLine> _theirsLines = [];
        private List<Models.ConflictLine> _resultLines = [];
        private List<Models.ConflictLineState> _lineStates = [];
        private Vector _scrollOffset = Vector.Zero;
        private Models.ConflictSelectedChunk _selectedChunk;
        private string _error = string.Empty;
    }
}
