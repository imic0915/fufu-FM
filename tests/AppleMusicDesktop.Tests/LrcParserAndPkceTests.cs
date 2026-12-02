using System.Security.Cryptography;
using System.Text;
using AppleMusicDesktop.Helpers;

namespace AppleMusicDesktop.Tests;

public sealed class LrcParserAndPkceTests
{
    [Fact]
    public void Parse_SyncedLrc_ExtractsTimestampsAndSortsLines()
    {
        const string lrc = """
            [ti:Sample Song]
            [ar:Sample Artist]
            [00:12.50]Second line
            [00:05.00]First line
            [00:25.125]Third line
            """;

        var doc = LrcParser.Parse(lrc, "本地导入", hasOfficialFlag: false);

        Assert.True(doc.IsSynced);
        Assert.Equal(3, doc.Lines.Count);
        Assert.Equal("First line", doc.Lines[0].Text);
        Assert.Equal(TimeSpan.FromSeconds(5), doc.Lines[0].Timestamp);
        Assert.Equal("Second line", doc.Lines[1].Text);
        Assert.Equal(TimeSpan.FromSeconds(12.5), doc.Lines[1].Timestamp);
        Assert.Equal("Third line", doc.Lines[2].Text);
    }

    [Fact]
    public void Parse_PlainTextLyrics_MarksIsSyncedFalse()
    {
        const string plain = """
            Line one
            Line two
            """;

        var doc = LrcParser.Parse(plain, "本地导入", hasOfficialFlag: true);

        Assert.False(doc.IsSynced);
        Assert.True(doc.HasOfficialLyricsFlag);
        Assert.Equal(2, doc.Lines.Count);
        Assert.Equal("Line one", doc.Lines[0].Text);
    }

    [Fact]
    public void PkceHelper_GeneratesValidVerifierChallengeAndState()
    {
        var verifier = PkceHelper.GenerateCodeVerifier();
        var challenge = PkceHelper.ComputeCodeChallenge(verifier);
        var state1 = PkceHelper.GenerateState();
        var state2 = PkceHelper.GenerateState();

        Assert.InRange(verifier.Length, 43, 128);
        Assert.DoesNotContain('+', verifier);
        Assert.DoesNotContain('/', verifier);
        Assert.DoesNotContain('=', verifier);

        var expectedHash = SHA256.HashData(Encoding.ASCII.GetBytes(verifier));
        var expectedChallenge = Convert.ToBase64String(expectedHash)
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');
        Assert.Equal(expectedChallenge, challenge);
        Assert.NotEqual(state1, state2);
    }

    [Fact]
    public void LoopbackOAuthListener_ParseQueryString_ExtractsCodeStateAndError()
    {
        var success = LoopbackOAuthListener.ParseQueryString("?code=AQD_code%201&state=st_abc");
        Assert.Equal("AQD_code 1", success["code"]);
        Assert.Equal("st_abc", success["state"]);

        var denied = LoopbackOAuthListener.ParseQueryString("?error=access_denied&state=st_xyz");
        Assert.Equal("access_denied", denied["error"]);
        Assert.Equal("st_xyz", denied["state"]);
    }
}
