using System;
using MediaBrowser.Common;
using MediaBrowser.Common.Plugins;
using MediaBrowser.Controller.Plugins;
using Emby.Plugin.MwoSubtitles.Configuration;

namespace Emby.Plugin.MwoSubtitles
{
    public class Plugin : BasePluginSimpleUI<PluginConfiguration>
    {
        public Plugin(IApplicationHost applicationHost)
            : base(applicationHost)
        {
            Instance = this;
        }

        public static Plugin Instance { get; private set; }

        public override string Name => "MWO 中文字幕库";

        public override Guid Id => new Guid("b8b4f6f1-1234-4c9d-9d67-2a4f8e1f0c3a");

        public override string Description => "从 mwo.me 搜索并下载中文、双语及英文字幕。";

        public PluginConfiguration Options => GetOptions();
    }
}
