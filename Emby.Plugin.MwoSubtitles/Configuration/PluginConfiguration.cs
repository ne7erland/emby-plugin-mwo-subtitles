using System;
using System.ComponentModel;
using Emby.Web.GenericEdit;
using Emby.Web.GenericEdit.Validation;
using MediaBrowser.Model.Attributes;

namespace Emby.Plugin.MwoSubtitles.Configuration
{
    public class PluginConfiguration : EditableOptionsBase
    {
        public override string EditorTitle => "MWO 中文字幕库";

        public override string EditorDescription =>
            "从 mwo.me 搜索并下载字幕。\n" +
            "不填账号也可以使用匿名配额（每小时 5 次、每天 10 次）；填写账号后可使用注册用户配额（每天 20 次）。\n" +
            "密码请填写站点完整密码，包括末尾特殊字符。";

        [DisplayName("站点地址")]
        [Description("字幕库首页地址，默认 https://mwo.me")]
        public string SiteUrl { get; set; } = "https://mwo.me";

        [DisplayName("用户名")]
        [Description("可选。留空则匿名下载。")]
        public string Username { get; set; }

        [DisplayName("密码")]
        [Description("可选。按站点密码原样填写，包含末尾逗号等特殊字符。")]
        [IsPassword]
        public string Password { get; set; }

        [DisplayName("自动登录")]
        [Description("填写账号后，在搜索和下载前自动登录以使用注册用户配额。")]
        public bool AutoLogin { get; set; } = true;

        [DisplayName("语言优先级")]
        [Description("逗号分隔：chs=简体, bi=双语, cht=繁体, en=英文。默认 chs,bi,cht,en。")]
        public string PreferredLanguages { get; set; } = "chs,bi,cht,en";

        [DisplayName("最多返回字幕数")]
        [Description("单个影片或剧集搜索结果的最大数量，范围 1-100。")]
        public int MaxResults { get; set; } = 30;

        [DisplayName("请求超时（秒）")]
        [Description("访问 mwo.me 的超时时间，范围 3-60 秒。")]
        public int RequestTimeoutSeconds { get; set; } = 15;

        [DisplayName("详细日志")]
        [Description("在 Emby 日志中记录搜索关键词、匹配到的影片和下载状态。不会记录密码。")]
        public bool VerboseLog { get; set; }

        protected override void Validate(ValidationContext context)
        {
            if (string.IsNullOrWhiteSpace(SiteUrl) ||
                !Uri.TryCreate(SiteUrl.Trim(), UriKind.Absolute, out var uri) ||
                (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            {
                context.AddValidationError("站点地址必须是有效的 http/https URL。");
                return;
            }

            SiteUrl = SiteUrl.Trim().TrimEnd('/');

            if (MaxResults < 1 || MaxResults > 100)
            {
                context.AddValidationError("最多返回字幕数必须在 1 到 100 之间。");
                return;
            }

            if (RequestTimeoutSeconds < 3 || RequestTimeoutSeconds > 60)
            {
                context.AddValidationError("请求超时必须在 3 到 60 秒之间。");
                return;
            }

            if ((string.IsNullOrWhiteSpace(Username) && !string.IsNullOrWhiteSpace(Password)) ||
                (!string.IsNullOrWhiteSpace(Username) && string.IsNullOrWhiteSpace(Password)))
            {
                context.AddValidationError("用户名和密码必须同时填写；如果只使用匿名配额，请都留空。");
            }
        }
    }
}
