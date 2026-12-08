using System.Security.Cryptography;
using System.Xml.Linq;
using MaiChartManager.Controllers.Charts.Services;
using MaiChartManager.Controllers.Mod;
using MaiChartManager.Models;
using MaiChartManager.Utils;
using Microsoft.Extensions.Logging.Abstractions;
using NAudio.Wave;

namespace MaiChartManager.Tests.Controllers.Charts;

[Collection("Static settings")]
public sealed class PracticeSongsTests
{
    [Fact]
    public async Task GeneratesTwoSongsThroughTheLibraryAndPreservesTheOriginal()
    {
        using var fixture = new Fixture();
        var source = fixture.Seed();
        var original = Snapshot(source);
        await fixture.Settings.RescanAll();
        var request = new PracticeSongs.Request([384], "A001", "Synthetic exercise", 0, 0, 0, 0);
        var result = await PracticeSongs.Generate(fixture.Settings, "A000", 10123, 3, request, null, default);
        Assert.Equal("A001", result.OptName);
        Assert.Equal(2, result.Ids.Distinct().Count());
        Assert.Equal(3, fixture.Settings.GetMusicList().Count);
        var opt = new MaiChartManager.Controllers.AssetDir.AssetDirController(fixture.Settings,
            NullLogger<MaiChartManager.Controllers.AssetDir.AssetDirController>.Instance, null!);
        var entry = Assert.Single(opt.GetAssetsDirs().Where(d => d.DirName == result.OptName));
        const string memo = "练习曲生成记录.txt";
        Assert.Contains(memo, entry.SubFiles);
        var text = opt.GetAssetDirTxtValue(new(result.OptName, memo));
        Assert.Contains("A000 / #10123 / MASTER", text);
        Assert.Contains("tick 0–384", text);
        Assert.Contains("前保留 0 拍", text);
        foreach (int id in result.Ids) Assert.Contains($"#{id}", text);
        for (int i = 0; i < 2; ++i)
        {
            var song = fixture.Settings.GetMusic(result.Ids[i], "A001");
            Assert.NotNull(song);
            Assert.Equal(20, song.Charts[3].LevelId);
            Assert.Equal(0, song.Charts[3].Level);
            Assert.Equal(0, song.Charts[3].LevelDecimal);
            var meta = XElement.Load(song.FilePath);
            Assert.Equal(120, (int)meta.Element("bpm")!);
            var chart = PracticeChart.Parse(File.ReadAllText(Path.Combine(Path.GetDirectoryName(song.FilePath)!, song.Charts[3].Path)));
            Assert.Equal(i == 0 ? 120 : 83.75, chart.BpmAt(0));
            var wave = await AudioConvert.GetCachedWavPath(song.CueId);
            Assert.NotNull(wave);
            using var reader = new WaveFileReader(wave);
            Assert.True(reader.Length > 0);
        }
        Assert.Equal(original, Snapshot(source));
        var published = Snapshot(Path.Combine(StaticSettings.StreamingAssets, "A001"));
        await Assert.ThrowsAnyAsync<IOException>(() => PracticeSongs.Generate(fixture.Settings, "A000", 10123, 3, request, null, default));
        Assert.Equal(published, Snapshot(Path.Combine(StaticSettings.StreamingAssets, "A001")));
        Assert.Empty(Directory.EnumerateDirectories(StaticSettings.StreamingAssets, ".mcm-*"));
    }

    [Fact]
    public async Task FindsAnUnusedSuffixAndDoesNotOverwriteALateOpt()
    {
        using var fixture = new Fixture();
        fixture.Seed();
        var game = StaticSettings.GamePath;
        var root = StaticSettings.StreamingAssets;
        foreach (var name in new[] { "A789", "n790", "N999" }) Directory.CreateDirectory(Path.Combine(root, name));
        var otherRoot = Directory.CreateDirectory(Path.Combine(game, "option", "N791")).FullName;
        File.WriteAllText(Path.Combine(otherRoot, "keep.txt"), "external");
        await fixture.Settings.RescanAll();
        string suggested = PracticeOpt.SuggestName(game);
        Assert.Equal("A792", suggested);
        var request = new PracticeSongs.Request([384], suggested, "Synthetic late Opt");
        var external = Directory.CreateDirectory(Path.Combine(root, suggested)).FullName;
        File.WriteAllText(Path.Combine(external, "keep.txt"), "other installer");
        await Assert.ThrowsAsync<IOException>(() => PracticeSongs.Generate(fixture.Settings, "A000", 10123, 3, request, null, default));
        Assert.Equal("other installer", File.ReadAllText(Assert.Single(Directory.GetFiles(external))));
        Assert.Equal("A793", PracticeOpt.SuggestName(game));
        Assert.Empty(Directory.EnumerateDirectories(root, ".mcm-*"));
    }

    [Fact]
    public async Task SecondBatchHasItsOwnCategoryResourcesAndSurvivesDeletionOfTheFirst()
    {
        using var fixture = new Fixture();
        var source = fixture.Seed();
        var original = Snapshot(source);
        await fixture.Settings.RescanAll();
        var request = new PracticeSongs.Request([384], "A789", "First exercise");
        var first = await PracticeSongs.Generate(fixture.Settings, "A000", 10123, 3, request, null, default);
        var second = await PracticeSongs.Generate(fixture.Settings, "A000", 10123, 3,
            request with {OptName = "A790", BaseTitle = "Second exercise"}, null, default);
        Assert.Empty(first.Ids.Intersect(second.Ids));
        var a = Path.Combine(StaticSettings.StreamingAssets, first.OptName);
        var b = Path.Combine(StaticSettings.StreamingAssets, second.OptName);
        foreach (var folder in new[] { "musicGenre", "musicVersion", "Common" })
        {
            var aFiles = Snapshot(Path.Combine(a, folder));
            var bFiles = Snapshot(Path.Combine(b, folder));
            Assert.Single(aFiles);
            Assert.Equal(aFiles, bFiles);
        }
        Assert.Equal(Path.Combine(fixture.GameRoot, "Sinmai_Data", "StreamingAssets", "A789"), Path.GetFullPath(a));
        Directory.Delete(a, true);
        await fixture.Settings.RescanAll();
        Assert.Equal(original, Snapshot(source));
        Assert.Equal(3, fixture.Settings.GetMusicList().Count);
        var genre = Assert.Single(StaticSettings.GenreList.Where(g => g.GenreName == PracticeOpt.Group));
        var version = Assert.Single(StaticSettings.VersionList.Where(v => v.GenreName == PracticeOpt.Group));
        foreach (var id in second.Ids)
        {
            var song = fixture.Settings.GetMusic(id, second.OptName);
            Assert.NotNull(song);
            Assert.Equal(genre.Id, song.GenreId);
            Assert.Equal(version.Id, song.AddVersionId);
            var wave = await AudioConvert.GetCachedWavPath(song.CueId);
            Assert.NotNull(wave);
            using var reader = new WaveFileReader(wave);
            Assert.True(reader.Length > 0);
        }
    }

    private static string[] Snapshot(string directory) => Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories)
        .Select(f => Path.GetRelativePath(directory, f) + ":" + Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(f))))
        .Order(StringComparer.Ordinal).ToArray();

    private sealed class Fixture : IDisposable
    {
        private readonly DirectoryInfo root = Directory.CreateTempSubdirectory("practice-tests-");
        private readonly string previousGame = StaticSettings.GamePath;
        private readonly List<GenreXml> previousGenres = StaticSettings.GenreList.ToList();
        private readonly List<VersionXml> previousVersions = StaticSettings.VersionList.ToList();
        private readonly Dictionary<string,string> previousAudio = new(StaticSettings.AcbAwb);
        private readonly Dictionary<int,string> previousJackets = new(StaticSettings.AssetBundleJacketMap);
        private readonly Dictionary<int,string> previousLooseJackets = new(StaticSettings.PseudoAssetBundleJacketMap);
        private readonly Dictionary<int,string> previousMovies = new(StaticSettings.MovieDataMap);
        private readonly string[] previousErrors = [..StaticSettings.StartupErrorsList];
        internal StaticSettings Settings { get; }
        internal string GameRoot => root.FullName;

        internal Fixture()
        {
            StaticSettings.GamePath = "";
            Settings = new(NullLogger<StaticSettings>.Instance, new ModConfigService(new MuModService(NullLogger<MuModService>.Instance, new NoNetwork())));
            StaticSettings.GamePath = root.FullName;
            Directory.CreateDirectory(StaticSettings.tempPath);
        }

        internal string Seed()
        {
            var a000 = Directory.CreateDirectory(Path.Combine(StaticSettings.StreamingAssets, "A000")).FullName;
            File.WriteAllText(Path.Combine(a000, "DataConfig.xml"), "<DataConfig><version><major>1</major><minor>70</minor><release>0</release></version></DataConfig>");
            var m = MusicXml.CreateNew(10123, root.FullName, "A000");
            var x = XElement.Load(m.FilePath);
            x.Element("name")!.SetElementValue("str", "Synthetic original");
            x.SetElementValue("bpm", 120);
            var master = x.Element("notesData")!.Elements("Notes").ElementAt(3);
            master.SetElementValue("isEnable", "true");
            master.SetElementValue("musicLevelID", 20);
            master.SetElementValue("level", 13);
            master.SetElementValue("levelDecimal", 9);
            x.Save(m.FilePath);
            File.WriteAllText(Path.Combine(Path.GetDirectoryName(m.FilePath)!, m.Charts[3].Path),
                "VERSION\t0.00.00\t1.03.00\nBPM_DEF\t120\t120\t120\t83.75\nMET_DEF\t4\t4\nRESOLUTION\t384\nCLK_DEF\t384\nCOMPATIBLE_CODE\tMA2\nBPM\t0\t0\t120\nBPM\t1\t0\t83.75\nTAP\t0\t96\t0\nTAP\t1\t96\t1\n");
            using var wav = new MemoryStream();
            using (var raw = new RawSourceWaveStream(new MemoryStream(new byte[44100 * 2 * 4]), new WaveFormat(44100, 16, 1))) WaveFileWriter.WriteWavFileToStream(wav, raw);
            wav.Position = 0;
            var sound = Directory.CreateDirectory(Path.Combine(a000, "SoundData"));
            Audio.SavePcmBank(Path.Combine(sound.FullName, "music000123.acb"), wav);
            return a000;
        }

        public void Dispose()
        {
            StaticSettings.GamePath = previousGame;
            StaticSettings.GenreList = previousGenres;
            StaticSettings.VersionList = previousVersions;
            StaticSettings.AcbAwb = previousAudio;
            StaticSettings.AssetBundleJacketMap = previousJackets;
            StaticSettings.PseudoAssetBundleJacketMap = previousLooseJackets;
            StaticSettings.MovieDataMap = previousMovies;
            StaticSettings.StartupErrorsList.Clear();
            StaticSettings.StartupErrorsList.AddRange(previousErrors);
            root.Delete(true);
        }
    }

    private sealed class NoNetwork : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => throw new InvalidOperationException("No network needed for the fixture.");
    }
}
