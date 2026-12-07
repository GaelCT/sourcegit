using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading.Tasks;

namespace SourceGit.Commands
{
    internal sealed class ConflictFile(string repo, string path)
    {
        public record IndexEntry(int Stage, string Mode, string ObjectId);
        public record Attributes(int MarkerSize, string WorkingTreeEncoding, bool Binary);

        public async Task<List<IndexEntry>> ReadIndexAsync()
        {
            var entries = new List<IndexEntry>();
            var data = await RunAsync("ls-files", "--unmerged", "-z", "--", path).ConfigureAwait(false);
            foreach (var record in Encoding.UTF8.GetString(data).Split('\0', StringSplitOptions.RemoveEmptyEntries))
            {
                var separator = record.IndexOf('\t');
                if (separator < 0 || !record.AsSpan(separator + 1).SequenceEqual(path.AsSpan()))
                    throw new IOException("Git returned an unexpected conflict path.");

                var fields = record[..separator].Split(' ');
                if (fields.Length != 3 || !int.TryParse(fields[2], out var stage) || stage is < 1 or > 3)
                    throw new IOException("Git returned an invalid unmerged index entry.");
                entries.Add(new IndexEntry(stage, fields[0], fields[1]));
            }

            return entries;
        }

        public async Task<Attributes> ReadAttributesAsync()
        {
            var data = await RunAsync("check-attr", "-z", "conflict-marker-size", "working-tree-encoding", "diff", "--", path)
                .ConfigureAwait(false);
            var fields = Encoding.UTF8.GetString(data).Split('\0');
            if (fields.Length != 10)
                throw new IOException("Git returned invalid conflict attributes.");

            var size = int.TryParse(fields[2], out var parsed) && parsed > 0 ? parsed : 7;
            var encoding = fields[5] is "unspecified" or "unset" or "set" ? null : fields[5];
            return new Attributes(size, encoding, fields[8] == "unset");
        }

        public Task<byte[]> ReadBlobAsync(IndexEntry entry) => RunAsync("cat-file", "blob", entry.ObjectId);

        public Task StageAsync() => RunAsync("add", "--", path);

        private async Task<byte[]> RunAsync(params string[] args)
        {
            var start = new ProcessStartInfo(Native.OS.GitExecutable)
            {
                WorkingDirectory = repo,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardErrorEncoding = Encoding.UTF8,
            };
            start.ArgumentList.Add("--no-pager");
            start.ArgumentList.Add("--literal-pathspecs");
            foreach (var arg in args)
                start.ArgumentList.Add(arg);

            using var process = Process.Start(start) ?? throw new IOException("Could not start Git.");
            using var output = new MemoryStream();
            var readOutput = process.StandardOutput.BaseStream.CopyToAsync(output);
            var readError = process.StandardError.ReadToEndAsync();
            await Task.WhenAll(readOutput, readError, process.WaitForExitAsync()).ConfigureAwait(false);
            if (process.ExitCode != 0)
                throw new IOException((await readError.ConfigureAwait(false)).Trim());

            return output.ToArray();
        }
    }
}
