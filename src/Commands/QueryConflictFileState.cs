using System;
using System.ComponentModel;
using System.IO;
using System.Threading.Tasks;

namespace SourceGit.Commands
{
    public class QueryConflictFileState(string repo, Models.Change change)
    {
        public async Task<Models.ConflictFileState> GetResultAsync()
        {
            try
            {
                var path = Path.Combine(repo, change.Path);
                if ((File.GetAttributes(path) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
                    return Models.ConflictFileState.Unknown;

                var attrs = await new ConflictFile(repo, change.Path).ReadAttributesAsync().ConfigureAwait(false);
                if (attrs.Binary)
                    return Models.ConflictFileState.UnmergedBinary;

                var bytes = await File.ReadAllBytesAsync(path).ConfigureAwait(false);
                var content = new Models.MergeConflictDocument(bytes, attrs.WorkingTreeEncoding, attrs.MarkerSize);
                return content.Regions.Count > 0 ? Models.ConflictFileState.UnmergedText : Models.ConflictFileState.Resolved;
            }
            catch (InvalidDataException)
            {
                return Models.ConflictFileState.Unknown;
            }
            catch (ArgumentException)
            {
                return Models.ConflictFileState.UnmergedBinary;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or Win32Exception or NotSupportedException)
            {
                return Models.ConflictFileState.Unknown;
            }
        }
    }
}
