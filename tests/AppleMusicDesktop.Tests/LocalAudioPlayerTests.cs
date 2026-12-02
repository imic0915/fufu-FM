using System.IO;
using System.Text;
using AppleMusicDesktop.Models;
using AppleMusicDesktop.Services;
using AppleMusicDesktop.Services.Interfaces;

namespace AppleMusicDesktop.Tests;

public sealed class LocalAudioPlayerTests
{
    [Fact]
    public void ParseFilenameFallback_ParsesTrackNumberArtistAndTitle()
    {
        var (trackNo, artist, title) = LocalMediaMetadataReader.ParseFilenameFallback(@"C:\Music\01 - Clara Vance - Neon Drift.flac");
        Assert.Equal(1, trackNo);
        Assert.Equal("Clara Vance", artist);
        Assert.Equal("Neon Drift", title);

        var (trackNo2, artist2, title2) = LocalMediaMetadataReader.ParseFilenameFallback(@"C:\Music\03. Morning Studies.mp3");
        Assert.Equal(3, trackNo2);
        Assert.Equal(string.Empty, artist2);
        Assert.Equal("Morning Studies", title2);
    }

    [Fact]
    public async Task LocalLibraryService_AndHybridCatalog_ScanWavFolderAutoLoadLyricsAndPersistLove()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), "local_lib_test_" + Guid.NewGuid().ToString("N"));
        var musicDir = Path.Combine(tempRoot, "Music", "Test Album");
        var artworkCache = Path.Combine(tempRoot, "ArtCache");
        Directory.CreateDirectory(musicDir);

        try
        {
            var wavPath = Path.Combine(musicDir, "02 - Synth Artist - Dusk Echo.wav");
            WriteMinimalWavFile(wavPath, durationSeconds: 1);
            await File.WriteAllTextAsync(
                Path.Combine(musicDir, "02 - Synth Artist - Dusk Echo.lrc"),
                "[00:00.10]Line one from sidecar\n[00:00.60]Line two from sidecar",
                Encoding.UTF8);
            await File.WriteAllBytesAsync(Path.Combine(musicDir, "cover.jpg"), [0xFF, 0xD8, 0xFF, 0xD9]);

            var settings = new SettingsService(tempRoot);
            var localLibrary = new LocalLibraryService(settings, artworkCache);
            var hybridCatalog = new HybridCatalogDataService(localLibrary, new PreviewCatalogDataService());

            Assert.True(hybridCatalog.IsPreviewMode);

            var count = await localLibrary.AddFolderAsync(Path.Combine(tempRoot, "Music"));
            Assert.Equal(1, count);
            Assert.False(hybridCatalog.IsPreviewMode);

            var song = Assert.Single(localLibrary.Songs);
            Assert.True(song.IsLocalFile);
            Assert.Equal("Dusk Echo", song.Title);
            Assert.Equal("Synth Artist", song.ArtistName);
            Assert.True(song.HasLyrics);
            Assert.EndsWith("cover.jpg", song.ArtworkUrl, StringComparison.OrdinalIgnoreCase);

            var search = await hybridCatalog.SearchAsync("Dusk");
            Assert.Single(search.Songs);

            await hybridCatalog.ToggleSongLoveStateAsync(song.Id);
            Assert.True(song.IsLoved);
            Assert.Contains(song.Id, settings.Options.LovedSongIds);

            var lyricsService = new LyricsService();
            var lyrics = await lyricsService.GetLyricsForSongAsync(song);
            Assert.True(lyrics.IsSynced);
            Assert.Equal(2, lyrics.Lines.Count);
            Assert.Equal("Line one from sidecar", lyrics.Lines[0].Text);

            // Verify real WinRT engine can load, pause, seek, and stop the generated WAV cleanly
            using var winrtEngine = new WinRtLocalAudioEngine();
            await winrtEngine.LoadAndPlayAsync(wavPath, 0.5, isMuted: false);
            Assert.True(winrtEngine.IsMediaLoaded);
            winrtEngine.Pause();
            winrtEngine.Seek(TimeSpan.Zero);
            winrtEngine.Stop();
            Assert.False(winrtEngine.IsMediaLoaded);
        }
        finally
        {
            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, recursive: true);
            }
        }
    }

    [Fact]
    public async Task PlaybackService_DelegatesLocalAudioTransportAndHandlesMediaEnded()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), "playback_local_test_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempRoot);

        try
        {
            var wav1 = Path.Combine(tempRoot, "one.wav");
            var wav2 = Path.Combine(tempRoot, "two.wav");
            WriteMinimalWavFile(wav1, 1);
            WriteMinimalWavFile(wav2, 1);

            var song1 = new Song { Id = "l1", Title = "One", ArtistName = "A", FilePath = wav1, Duration = TimeSpan.FromSeconds(120) };
            var song2 = new Song { Id = "l2", Title = "Two", ArtistName = "A", FilePath = wav2, Duration = TimeSpan.FromSeconds(90) };

            var engine = new FakeLocalAudioEngine();
            var queue = new QueueService();
            using var playback = new PlaybackService(queue, new SettingsService(tempRoot), engine);

            await playback.PlaySongAsync(song1, [song1, song2]);
            Assert.Equal(wav1, engine.LoadedPath);
            Assert.True(engine.IsPlaying);
            Assert.Equal(PlaybackStatus.Playing, playback.Snapshot.Status);

            await playback.TogglePlayPauseAsync();
            Assert.False(engine.IsPlaying);
            Assert.Equal(PlaybackStatus.Paused, playback.Snapshot.Status);

            await playback.TogglePlayPauseAsync();
            Assert.True(engine.IsPlaying);

            await playback.SeekAsync(TimeSpan.FromSeconds(30));
            Assert.Equal(TimeSpan.FromSeconds(30), engine.SeekedPosition);

            await playback.SetVolumeAsync(0.35);
            Assert.Equal(0.35, engine.Volume, 2);

            var nextPlayed = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            playback.SnapshotChanged += (_, snap) =>
            {
                if (snap.CurrentSong?.Id == "l2")
                {
                    nextPlayed.TrySetResult(true);
                }
            };

            engine.SimulateMediaEnded();
            await nextPlayed.Task.WaitAsync(TimeSpan.FromSeconds(2));
            Assert.Equal(wav2, engine.LoadedPath);
            Assert.Equal("l2", playback.Snapshot.CurrentSong?.Id);
        }
        finally
        {
            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, recursive: true);
            }
        }
    }

    [Fact]
    public async Task LocalLibraryService_RemoveTrack_ExcludesFromFolderScanReimportsCleanlyAndStopsPlayback()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), "local_remove_test_" + Guid.NewGuid().ToString("N"));
        var musicDir = Path.Combine(tempRoot, "Music");
        Directory.CreateDirectory(musicDir);

        try
        {
            var wav1 = Path.GetFullPath(Path.Combine(musicDir, "01 - Artist - Track One.wav"));
            var wav2 = Path.GetFullPath(Path.Combine(musicDir, "02 - Artist - Track Two.wav"));
            WriteMinimalWavFile(wav1, 1);
            WriteMinimalWavFile(wav2, 1);

            var settings = new SettingsService(tempRoot);
            var localLib = new LocalLibraryService(settings, tempRoot);
            var engine = new FakeLocalAudioEngine();
            using var playback = new PlaybackService(new QueueService(), settings, engine);

            await localLib.AddFolderAsync(musicDir);
            Assert.Equal(2, localLib.Songs.Count);

            var song1 = Assert.Single(localLib.Songs, s => string.Equals(s.FilePath, wav1, StringComparison.OrdinalIgnoreCase));
            await playback.PlaySongAsync(song1, localLib.Songs);
            Assert.Equal(PlaybackStatus.Playing, playback.Snapshot.Status);

            // Stop playback before removing from library (keeps file on disk, excludes from watched folder)
            await playback.StopIfSongActiveAsync(song1.Id);
            Assert.Null(playback.Snapshot.CurrentSong);
            Assert.Equal(PlaybackStatus.Stopped, playback.Snapshot.Status);

            await localLib.RemoveTrackAsync(song1.Id, deleteFileToRecycleBin: false);
            Assert.True(File.Exists(wav1));
            Assert.Single(localLib.Songs);
            Assert.Contains(wav1, settings.Options.ExcludedLocalFiles, StringComparer.OrdinalIgnoreCase);

            // Rescan must continue respecting exclusion
            await localLib.RescanAllAsync();
            Assert.Single(localLib.Songs);

            // Explicitly adding the file again clears its exclusion entry
            await localLib.AddFilesAsync([wav1]);
            Assert.Equal(2, localLib.Songs.Count);
            Assert.DoesNotContain(wav1, settings.Options.ExcludedLocalFiles, StringComparer.OrdinalIgnoreCase);
        }
        finally
        {
            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, recursive: true);
            }
        }
    }

    private static void WriteMinimalWavFile(string path, int durationSeconds)
    {
        const int sampleRate = 8000;
        const short bitsPerSample = 8;
        const short channels = 1;
        var dataSize = sampleRate * channels * (bitsPerSample / 8) * durationSeconds;

        using var fs = File.Create(path);
        using var bw = new BinaryWriter(fs);
        bw.Write(Encoding.ASCII.GetBytes("RIFF"));
        bw.Write(36 + dataSize);
        bw.Write(Encoding.ASCII.GetBytes("WAVE"));
        bw.Write(Encoding.ASCII.GetBytes("fmt "));
        bw.Write(16);
        bw.Write((short)1);
        bw.Write(channels);
        bw.Write(sampleRate);
        bw.Write(sampleRate * channels * (bitsPerSample / 8));
        bw.Write((short)(channels * (bitsPerSample / 8)));
        bw.Write(bitsPerSample);
        bw.Write(Encoding.ASCII.GetBytes("data"));
        bw.Write(dataSize);
        bw.Write(new byte[dataSize]);
    }

    private sealed class FakeLocalAudioEngine : ILocalAudioEngine
    {
        public bool IsMediaLoaded { get; private set; }
        public bool IsPlaying { get; private set; }
        public string LoadedPath { get; private set; } = string.Empty;
        public TimeSpan Position => SeekedPosition;
        public TimeSpan Duration { get; private set; } = TimeSpan.FromSeconds(120);
        public TimeSpan SeekedPosition { get; private set; }
        public double Volume { get; private set; }

#pragma warning disable CS0067
        public event EventHandler<TimeSpan>? MediaOpened;
        public event EventHandler? MediaEnded;
        public event EventHandler<string>? MediaFailed;
#pragma warning restore CS0067

        public Task LoadAndPlayAsync(string filePath, double volume, bool isMuted, CancellationToken cancellationToken = default)
        {
            LoadedPath = filePath;
            Volume = volume;
            IsMediaLoaded = true;
            IsPlaying = true;
            SeekedPosition = TimeSpan.Zero;
            return Task.CompletedTask;
        }

        public void Play() => IsPlaying = true;
        public void Pause() => IsPlaying = false;
        public void Stop()
        {
            IsPlaying = false;
            IsMediaLoaded = false;
        }

        public void Seek(TimeSpan position) => SeekedPosition = position;
        public void SetVolume(double volume, bool isMuted) => Volume = volume;
        public void SimulateMediaEnded() => MediaEnded?.Invoke(this, EventArgs.Empty);
        public void Dispose() { }
    }
}
