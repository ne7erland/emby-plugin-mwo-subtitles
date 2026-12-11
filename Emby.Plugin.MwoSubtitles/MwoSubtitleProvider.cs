using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Emby.Plugin.MwoSubtitles.Configuration;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Controller.Subtitles;
using MediaBrowser.Model.Logging;
using MediaBrowser.Model.Providers;

namespace Emby.Plugin.MwoSubtitles
{
    public sealed class MwoSubtitleProvider : ISubtitleProvider
    {
        private readonly ILogger _logger;

        public MwoSubtitleProvider(ILogger logger)
        {
            _logger = logger;
        }

        public string Name => "MWO 中文字幕库";

        public IEnumerable<string> CurrentSupportedLanguages => new[]
        {
            "zh", "chi", "zho", "zh-CN", "zh-Hans", "zh-TW", "zh-Hant", "zh-HK", "en", "eng"
        };

        public IEnumerable<VideoContentType> SupportedMediaTypes => new[]
        {
            VideoContentType.Movie, VideoContentType.Episode
        };

        public async Task<IEnumerable<RemoteSubtitleInfo>> Search(SubtitleSearchRequest request, CancellationToken cancellationToken)
        {
            using (var client = new MwoClient(GetConfiguration(), _logger))
            {
                return await client.SearchAsync(request, cancellationToken).ConfigureAwait(false);
            }
        }

        public async Task<SubtitleResponse> GetSubtitles(string id, CancellationToken cancellationToken)
        {
            using (var client = new MwoClient(GetConfiguration(), _logger))
            {
                return await client.GetSubtitleAsync(id, cancellationToken).ConfigureAwait(false);
            }
        }

        private static PluginConfiguration GetConfiguration()
        {
            return Plugin.Instance?.Options ?? new PluginConfiguration();
        }
    }
}
