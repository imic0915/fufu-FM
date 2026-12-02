using System.IO;
using System.Text;
using AppleMusicDesktop.Helpers;
using AppleMusicDesktop.Models;
using AppleMusicDesktop.Services.Interfaces;

namespace AppleMusicDesktop.Services;

/// <summary>
/// Resolves lyrics state cleanly:
/// auto-loads same-folder .lrc sidecars for local audio tracks, supports manual .lrc import,
/// and never fabricates lyrics or timestamps when unavailable.
/// </summary>
public sealed class LyricsService : ILyricsService
{
    private readonly Dictionary<string, LyricsDocument> _importedBySongId = new(StringComparer.Ordinal);

    static LyricsService()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }

    public async Task<LyricsDocument> GetLyricsForSongAsync(Song? song, CancellationToken cancellationToken = default)
    {
        if (song is null)
        {
            return new LyricsDocument
            {
                StatusMessage = "选择任意歌曲开始播放后，可在此查看或导入本地 .lrc 歌词文件。"
            };
        }

        if (_importedBySongId.TryGetValue(song.Id, out var imported))
        {
            return imported;
        }

        if (song.IsLocalFile)
        {
            var sidecarPath = LocalMediaMetadataReader.FindSidecarLyricsPath(song.FilePath);
            if (!string.IsNullOrEmpty(sidecarPath) && File.Exists(sidecarPath))
            {
                var content = await ReadTextSmartEncodingAsync(sidecarPath, cancellationToken).ConfigureAwait(false);
                var doc = LrcParser.Parse(content, $"本地同目录歌词：{Path.GetFileName(sidecarPath)}", hasOfficialFlag: true);
                return doc;
            }
        }

        var officialStatus = song.IsLocalFile
            ? "未在歌曲同目录检测到同名 .lrc 歌词文件。\n\n可将同名 .lrc 放到歌曲同文件夹下自动识别，或点击下方「导入本地 .lrc 歌词」手动载入。"
            : song.HasLyrics
                ? "YouTube Music / YouTube 官方公开 API 暂未开放逐行歌词文本接口，因此不伪造歌词正文或时间戳。\n\n您可以通过下方「导入本地 .lrc 歌词」体验逐行高亮、自动滚动与字号调节。"
                : "该曲目暂无可用的官方歌词数据，您仍可导入本地 .lrc 文件进行歌词预览。";

        return new LyricsDocument
        {
            HasOfficialLyricsFlag = song.HasLyrics,
            IsSynced = false,
            SourceLabel = song.IsLocalFile ? "本地歌词提示" : "歌词状态提示",
            StatusMessage = officialStatus,
            Lines = Array.Empty<LyricLine>()
        };
    }

    public async Task<LyricsDocument> LoadLocalLrcAsync(Song song, string lrcFilePath, CancellationToken cancellationToken = default)
    {
        var content = await ReadTextSmartEncodingAsync(lrcFilePath, cancellationToken).ConfigureAwait(false);
        var fileName = Path.GetFileName(lrcFilePath);
        var doc = LrcParser.Parse(content, $"本地导入：{fileName}", song.HasLyrics);
        _importedBySongId[song.Id] = doc;
        return doc;
    }

    public void ClearImportedLyrics(string songId)
    {
        _importedBySongId.Remove(songId);
    }

    private static async Task<string> ReadTextSmartEncodingAsync(string path, CancellationToken cancellationToken)
    {
        var bytes = await File.ReadAllBytesAsync(path, cancellationToken).ConfigureAwait(false);
        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
        {
            return Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);
        }

        if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE)
        {
            return Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2);
        }

        try
        {
            return new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true).GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            // Older Chinese .lrc files are frequently saved as GB18030/GBK.
            return Encoding.GetEncoding(936).GetString(bytes);
        }
    }
}
