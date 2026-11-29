using GestionCarp.Core.Rename;
using GestionCarp.Core.Rename.Rules;
using GestionCarp.Core.Series;

namespace GestionCarp.Core.Tests;

public class EpisodeTitleTests
{
    private const string SearchJson = """
    [
      {"score":0.9,"show":{"id":169,"name":"Breaking Bad","premiered":"2008-01-20","language":"English","status":"Ended","network":{"name":"AMC"}}},
      {"score":0.5,"show":{"id":9999,"name":"Breaking Bad Fan Show","premiered":null,"language":null,"status":"Running","network":null,"webChannel":{"name":"YouTube"}}},
      {"score":0.1,"show":{"name":"sin id"}}
    ]
    """;

    private const string EpisodesJson = """
    [
      {"id":1,"name":"Pilot","season":1,"number":1,"type":"regular"},
      {"id":2,"name":"Cat's in the Bag...","season":1,"number":2,"type":"regular"},
      {"id":3,"name":"Especial","season":1,"number":null,"type":"significant_special"},
      {"id":4,"name":"Seven Thirty-Seven","season":2,"number":1,"type":"regular"},
      {"id":5,"name":"Grilled: Part 1/2","season":2,"number":2,"type":"regular"}
    ]
    """;

    [Fact]
    public void ParsesSearchResults()
    {
        var shows = TvMazeClient.ParseSearch(SearchJson);
        Assert.Equal(2, shows.Count);
        Assert.Equal(new ShowInfo(169, "Breaking Bad", 2008, "AMC", "English", "Ended"), shows[0]);
        Assert.Equal(("YouTube", (int?)null), (shows[1].Network, shows[1].Year));
    }

    [Fact]
    public void ParsesEpisodesSkippingSpecials()
    {
        var guide = TvMazeClient.ParseEpisodes(169, "Breaking Bad", EpisodesJson);
        Assert.Equal(4, guide.Count);
        Assert.Equal("Seven Thirty-Seven", guide.Title(2, 1));
        Assert.Null(guide.Title(1, 3));
        Assert.Equal("Seven Thirty-Seven", guide.AbsoluteTitle(3));
    }

    [Fact]
    public void SeriesTemplateUsesOfficialTitles()
    {
        EpisodeGuideCache.Set(TvMazeClient.ParseEpisodes(169, "Breaking Bad", EpisodesJson));
        var rule = new SeriesTemplateRule { Template = "{serie} - T{temp:00}E{ep:00} - {titulo}", ShowId = 169, ShowName = "Breaking Bad" };
        RenameContext Ctx(string path) => new(0, 0, 1, path, false);

        Assert.Equal("Breaking Bad - T01E02 - Cat's in the Bag.mkv", rule.Apply("bb.s01e02.720p.mkv", Ctx("/x/bb.s01e02.720p.mkv")));
        Assert.Equal("Breaking Bad - T02E02 - Grilled - Part 1-2.mkv", rule.Apply("bb 2x02.mkv", Ctx("/x/bb 2x02.mkv")));
        // Sin temporada: numeración absoluta.
        Assert.Equal("Breaking Bad - T01E03 - Seven Thirty-Seven.mkv", rule.Apply("Cap 03.mkv", Ctx("/x/Cap 03.mkv")));
        // Episodio que no está en la guía: se queda el título del nombre del archivo.
        Assert.Equal("Breaking Bad - T05E09 - blood money.mkv", rule.Apply("bb.s05e09.blood.money.mkv", Ctx("/x/bb.s05e09.blood.money.mkv")));

        // Lo que se escribe en «Serie» tiene prioridad sobre el nombre de TVMaze.
        rule.SeriesName = "BB";
        Assert.StartsWith("BB - T01E01 - Pilot", rule.Apply("bb.s01e01.mkv", Ctx("/x/bb.s01e01.mkv")));
    }

    [Fact]
    public void PresetKeepsTheChosenShow()
    {
        var copy = PresetStore.Clone(new RenameRule[] { new SeriesTemplateRule { ShowId = 169, ShowName = "Breaking Bad" } });
        var rule = Assert.IsType<SeriesTemplateRule>(copy[0]);
        Assert.Equal((169, "Breaking Bad", true), (rule.ShowId, rule.ShowName, rule.HasShow));
    }
}
