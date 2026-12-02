using AppleMusicDesktop.Models;

namespace AppleMusicDesktop.Services.Interfaces;

public interface ILyricsService
{
    Task<LyricsDocument> GetLyricsForSongAsync(Song? song, CancellationToken cancellationToken = default);
    Task<LyricsDocument> LoadLocalLrcAsync(Song song, string lrcFilePath, CancellationToken cancellationToken = default);
    void ClearImportedLyrics(string songId);
}
