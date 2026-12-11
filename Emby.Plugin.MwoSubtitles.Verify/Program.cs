using Emby.Plugin.MwoSubtitles;
using Emby.Plugin.MwoSubtitles.Configuration;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Controller.Subtitles;
using MediaBrowser.Model.Entities;

var config = new PluginConfiguration
{
    SiteUrl = Environment.GetEnvironmentVariable("MWO_SITE") ?? "https://mwo.me",
    Username = Environment.GetEnvironmentVariable("MWO_USER"),
    Password = Environment.GetEnvironmentVariable("MWO_PASS"),
    AutoLogin = true,
    MaxResults = 10,
    RequestTimeoutSeconds = 20,
    VerboseLog = true
};

var tests = new[]
{
    new SubtitleSearchRequest
    {
        Language = "zh-CN",
        ContentType = VideoContentType.Episode,
        SeriesName = "The Copenhagen Test",
        Name = "Glass House",
        IndexNumber = 2,
        ParentIndexNumber = 1,
        ProductionYear = 2025,
        ProviderIds = new ProviderIdDictionary { ["Imdb"] = "tt31314791" },
        MediaPath = "The.Copenhagen.Test.S01E02.Glass.House.mkv"
    },
    new SubtitleSearchRequest
    {
        Language = "zh-CN",
        ContentType = VideoContentType.Movie,
        Name = "北欧人",
        ProductionYear = 2022,
        ProviderIds = new ProviderIdDictionary { ["Imdb"] = "tt11138512" },
        MediaPath = "The.Northman.2022.mkv"
    }
};

using var client = new MwoClient(config, null);

foreach (var request in tests)
{
    Console.WriteLine($"=== SEARCH {request.SeriesName ?? request.Name} ===");
    var results = await client.SearchAsync(request, CancellationToken.None);
    Console.WriteLine($"结果数: {results.Count}");
    foreach (var item in results.Take(5))
    {
        Console.WriteLine($"- {item.Name} | lang={item.Language} | fmt={item.Format} | id={item.Id[..Math.Min(24, item.Id.Length)]}...");
    }

    var first = results.FirstOrDefault();
    if (first != null)
    {
        var subtitle = await client.GetSubtitleAsync(first.Id, CancellationToken.None);
        using var reader = new StreamReader(subtitle.Stream);
        var text = await reader.ReadToEndAsync();
        Console.WriteLine($"下载成功: fmt={subtitle.Format}, lang={subtitle.Language}, bytes={text.Length}, 前80字={text.Replace("\n", " ")[..Math.Min(80, text.Length)]}");
    }
}
