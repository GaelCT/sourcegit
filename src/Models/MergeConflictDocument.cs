using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace SourceGit.Models
{
    internal sealed class MergeConflictDocument
    {
        internal readonly record struct Line(string Text, string Ending);

        public List<Line> Lines { get; }
        public List<ConflictRegion> Regions { get; } = [];
        public string PreferredEnding { get; }
        public Encoding Encoding { get; }
        public byte[] Preamble { get; private set; }
        private readonly bool _uniformEndings;

        public MergeConflictDocument(byte[] bytes, string encodingName, int markerSize)
        {
            var (text, encoding, preamble) = Decode(bytes, encodingName);
            Encoding = encoding;
            Preamble = preamble;
            Lines = SplitLines(text);
            var endings = Lines.Where(line => line.Ending.Length != 0)
                .GroupBy(line => line.Ending).OrderByDescending(group => group.Count()).ToList();
            PreferredEnding = endings.FirstOrDefault()?.Key ?? "\n";
            _uniformEndings = endings.Count <= 1;
            ParseRegions(markerSize);
        }

        public static string DecodeVersion(byte[] bytes) => Decode(bytes, null).Text;

        public void RestoreSharedUtf8Preamble(byte[] ours, byte[] theirs)
        {
            // Git can move the BOM into each side of a conflict that starts on the first line.
            var utf8Preamble = System.Text.Encoding.UTF8.GetPreamble();
            if (Preamble.Length != 0 || Encoding.CodePage != 65001 || Regions.Count == 0 ||
                Regions[0].StartLineInOriginal != 0 ||
                !ours.AsSpan().StartsWith(utf8Preamble) || !theirs.AsSpan().StartsWith(utf8Preamble))
                return;

            var first = Regions[0];
            var theirsStart = first.SeparatorLine + 1;
            if (first.OursEnd <= 1 || theirsStart >= first.EndLineInOriginal ||
                !Lines[1].Text.StartsWith('\uFEFF') || !Lines[theirsStart].Text.StartsWith('\uFEFF'))
                return;

            Lines[1] = Lines[1] with { Text = Lines[1].Text[1..] };
            Lines[theirsStart] = Lines[theirsStart] with { Text = Lines[theirsStart].Text[1..] };
            Preamble = utf8Preamble;
        }

        public string NormalizeEditedResult(string text)
        {
            if (!_uniformEndings)
                return text;
            var normalized = text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
            return PreferredEnding == "\n" ? normalized : normalized.Replace("\n", PreferredEnding, StringComparison.Ordinal);
        }

        public byte[] Encode(string value)
        {
            var bytes = new byte[Preamble.Length + Encoding.GetByteCount(value)];
            Preamble.CopyTo(bytes, 0);
            Encoding.GetBytes(value.AsSpan(), bytes.AsSpan(Preamble.Length));
            return bytes;
        }

        public string BuildResult(string oursVersion, string theirsVersion)
        {
            var result = new List<Line>();
            var offset = 0;
            foreach (var region in Regions)
            {
                result.AddRange(Lines.GetRange(offset, region.StartLineInOriginal - offset));
                var resolution = GetResolution(region);
                if (region.EndLineInOriginal == Lines.Count - 1 &&
                    region.ResolutionType != ConflictResolution.Custom &&
                    resolution.Count > 0)
                {
                    var (last, side) = resolution[^1];
                    var version = side == ConflictLineType.Ours ? oursVersion : theirsVersion;
                    if (!string.IsNullOrEmpty(version) && version[^1] is not ('\r' or '\n'))
                    {
                        var startOfLast = version.LastIndexOfAny(['\r', '\n']) + 1;
                        if (version.AsSpan(startOfLast).SequenceEqual(last.Text.AsSpan()))
                            resolution[^1] = (last with { Ending = string.Empty }, side);
                    }
                }
                result.AddRange(resolution.Select(line => line.Line));
                offset = region.EndLineInOriginal + 1;
            }
            result.AddRange(Lines.GetRange(offset, Lines.Count - offset));

            var builder = new StringBuilder();
            for (var i = 0; i < result.Count; i++)
            {
                var line = result[i];
                builder.Append(line.Text);
                builder.Append(i < result.Count - 1 && line.Ending.Length == 0 ? PreferredEnding : line.Ending);
            }
            return builder.ToString();
        }

        public List<(Line Line, ConflictLineType Side)> GetResolution(ConflictRegion region)
        {
            var result = new List<(Line, ConflictLineType)>();
            switch (region.ResolutionType)
            {
                case ConflictResolution.UseOurs:
                    AddOurs();
                    break;
                case ConflictResolution.UseTheirs:
                    AddTheirs();
                    break;
                case ConflictResolution.UseBothMineFirst:
                    AddOurs();
                    AddTheirs();
                    break;
                case ConflictResolution.UseBothTheirsFirst:
                    AddTheirs();
                    AddOurs();
                    break;
                case ConflictResolution.Custom:
                    foreach (var line in SplitLines(region.CustomContent))
                        result.Add((line.Ending.Length == 0 ? line : line with { Ending = PreferredEnding }, ConflictLineType.Common));
                    break;
            }

            return result;

            void AddOurs()
            {
                for (var i = region.StartLineInOriginal + 1; i < region.OursEnd; i++)
                    result.Add((Lines[i], ConflictLineType.Ours));
            }

            void AddTheirs()
            {
                for (var i = region.SeparatorLine + 1; i < region.EndLineInOriginal; i++)
                    result.Add((Lines[i], ConflictLineType.Theirs));
            }
        }

        public string GetCustomTemplate(ConflictRegion region)
        {
            if (region.ResolutionType == ConflictResolution.Custom)
                return region.CustomContent;
            if (region.IsResolved)
                return string.Concat(GetResolution(region).Select(line => line.Line.Text + line.Line.Ending));

            return string.Concat(Lines.GetRange(region.StartLineInOriginal + 1,
                region.OursEnd - region.StartLineInOriginal - 1).Select(line => line.Text + line.Ending));
        }

        public bool HasOriginalMarkers(string text)
        {
            var headers = Regions.Select(region => Lines[region.StartLineInOriginal].Text).ToHashSet(StringComparer.Ordinal);
            return SplitLines(text).Any(line => headers.Contains(line.Text));
        }

        private void ParseRegions(int size)
        {
            for (var i = 0; i < Lines.Count; i++)
            {
                if (!IsMarker(Lines[i].Text, '<', size))
                    continue;

                var start = i++;
                var baseLine = -1;
                ReadUntil(ref i, '|', '=');
                if (IsMarker(Lines[i].Text, '|', size))
                {
                    baseLine = i++;
                    ReadUntil(ref i, '=');
                }
                var separator = i++;
                ReadUntil(ref i, '>');
                Regions.Add(new ConflictRegion
                {
                    StartLineInOriginal = start,
                    EndLineInOriginal = i,
                    SeparatorLine = separator,
                    OursEnd = baseLine < 0 ? separator : baseLine,
                });
            }

            void ReadUntil(ref int position, char marker, char alternate = '\0')
            {
                for (; position < Lines.Count; position++)
                {
                    var text = Lines[position].Text;
                    if (IsMarker(text, marker, size) || alternate != '\0' && IsMarker(text, alternate, size))
                        return;
                    if (IsMarker(text, '<', size) || IsMarker(text, '=', size) ||
                        IsMarker(text, '>', size) || IsMarker(text, '|', size))
                        break;
                }

                throw new InvalidDataException("The conflict has incomplete or nested markers.");
            }
        }

        private static bool IsMarker(string line, char marker, int size)
        {
            if (line.Length < size || line.AsSpan(0, size).ContainsAnyExcept(marker))
                return false;
            if (line.Length == size)
                return true;
            return marker != '=' && line[size] == ' ';
        }

        private static List<Line> SplitLines(string text)
        {
            var lines = new List<Line>();
            for (var start = 0; start < text.Length;)
            {
                var relative = text.AsSpan(start).IndexOfAny('\r', '\n');
                if (relative < 0)
                {
                    lines.Add(new Line(text[start..], string.Empty));
                    break;
                }

                var end = start + relative;
                var next = end + (text[end] == '\r' && end + 1 < text.Length && text[end + 1] == '\n' ? 2 : 1);
                lines.Add(new Line(text[start..end], text[end..next]));
                start = next;
            }
            return lines;
        }

        private static (string Text, Encoding Encoding, byte[] Preamble) Decode(byte[] bytes, string encodingName)
        {
            // Test longer signatures first because UTF-32 little-endian begins with the UTF-16 signature.
            Encoding[] bomEncodings =
            [
                new UTF32Encoding(false, true, true),
                new UTF32Encoding(true, true, true),
                new UTF8Encoding(true, true),
                new UnicodeEncoding(false, true, true),
                new UnicodeEncoding(true, true, true),
            ];
            foreach (var encoding in bomEncodings)
            {
                var preamble = encoding.GetPreamble();
                if (bytes.AsSpan().StartsWith(preamble))
                    return (DecodeChecked(encoding, bytes.AsSpan(preamble.Length)), encoding, preamble);
            }

            var fallback = encodingName?.ToUpperInvariant() switch
            {
                null or "UTF-8" => new UTF8Encoding(false, true),
                "UTF-16LE" => new UnicodeEncoding(false, false, true),
                "UTF-16BE" => new UnicodeEncoding(true, false, true),
                _ => Encoding.GetEncoding(encodingName, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback),
            };
            return (DecodeChecked(fallback, bytes), fallback, []);
        }

        private static string DecodeChecked(Encoding encoding, ReadOnlySpan<byte> bytes)
        {
            var text = encoding.GetString(bytes);
            if (text.Contains('\0', StringComparison.Ordinal))
                throw new ArgumentException("The file contains binary data.");
            return text;
        }

        static MergeConflictDocument() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }
}
