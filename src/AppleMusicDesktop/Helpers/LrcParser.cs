using System.Text.RegularExpressions;
using AppleMusicDesktop.Models;

namespace AppleMusicDesktop.Helpers;

/// <summary>
/// Parses standard .lrc synchronized or plain-text lyrics files imported locally by the user.
/// </summary>
public static partial class LrcParser
{
    [GeneratedRegex(@"\[(\d{1,2}):(\d{2})(?:\.(\d{1,3}))?\]", RegexOptions.Compiled)]
    private static partial Regex TimestampRegex();

    public static LyricsDocument Parse(string rawContent, string sourceLabel, bool hasOfficialFlag)
    {
        if (string.IsNullOrWhiteSpace(rawContent))
        {
            return new LyricsDocument
            {
                HasOfficialLyricsFlag = hasOfficialFlag,
                IsSynced = false,
                SourceLabel = sourceLabel,
                StatusMessage = "导入的文件内容为空。",
                Lines = Array.Empty<LyricLine>()
            };
        }

        var syncedLines = new List<LyricLine>();
        var plainLines = new List<LyricLine>();

        var rows = rawContent.Split(["\r\n", "\n", "\r"], StringSplitOptions.None);
        foreach (var rawRow in rows)
        {
            var line = rawRow.Trim();
            if (string.IsNullOrEmpty(line))
            {
                continue;
            }

            // Skip LRC metadata tags such as [ti:...], [ar:...], [al:...]
            if (line.StartsWith('[') && line.Contains(':') && !TimestampRegex().IsMatch(line))
            {
                continue;
            }

            var matches = TimestampRegex().Matches(line);
            if (matches.Count > 0)
            {
                var lyricText = TimestampRegex().Replace(line, string.Empty).Trim();
                if (string.IsNullOrEmpty(lyricText))
                {
                    lyricText = "···";
                }

                foreach (Match match in matches)
                {
                    var minutes = int.Parse(match.Groups[1].Value);
                    var seconds = int.Parse(match.Groups[2].Value);
                    var msGroup = match.Groups[3].Value;
                    var milliseconds = msGroup.Length switch
                    {
                        0 => 0,
                        1 => int.Parse(msGroup) * 100,
                        2 => int.Parse(msGroup) * 10,
                        _ => int.Parse(msGroup[..3])
                    };

                    syncedLines.Add(new LyricLine
                    {
                        Timestamp = new TimeSpan(0, 0, minutes, seconds, milliseconds),
                        Text = lyricText
                    });
                }
            }
            else
            {
                plainLines.Add(new LyricLine { Timestamp = null, Text = line });
            }
        }

        if (syncedLines.Count > 0)
        {
            syncedLines.Sort((a, b) => Nullable.Compare(a.Timestamp, b.Timestamp));
            return new LyricsDocument
            {
                HasOfficialLyricsFlag = hasOfficialFlag,
                IsSynced = true,
                SourceLabel = sourceLabel,
                StatusMessage = "已加载本地同步歌词（.lrc）",
                Lines = syncedLines
            };
        }

        return new LyricsDocument
        {
            HasOfficialLyricsFlag = hasOfficialFlag,
            IsSynced = false,
            SourceLabel = sourceLabel,
            StatusMessage = "已加载本地普通文本歌词",
            Lines = plainLines
        };
    }
}
