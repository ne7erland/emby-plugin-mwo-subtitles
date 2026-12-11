using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Emby.Plugin.MwoSubtitles.Configuration;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Controller.Subtitles;
using MediaBrowser.Model.Globalization;
using MediaBrowser.Model.Logging;
using MediaBrowser.Model.Providers;

namespace Emby.Plugin.MwoSubtitles
{
    /// <summary>
    /// mwo.me 站点访问与页面解析。站点没有公开 API，这里只使用网页表单和下载直链。
    /// </summary>
    public sealed class MwoClient : IDisposable
    {
        private static readonly Regex CardRegex = new Regex(
            @"<a\s+class=""card""\s+href=""(?<href>/t/[^""]+)""[^>]*>(?<body>.*?)</a>",
            RegexOptions.IgnoreCase | RegexOptions.Singleline);

        private static readonly Regex CardZhRegex = new Regex(
            @"<span\s+class=""card-zh"">(?<value>.*?)</span>",
            RegexOptions.IgnoreCase | RegexOptions.Singleline);

        private static readonly Regex CardEnRegex = new Regex(
            @"<span\s+class=""card-en"">(?<value>.*?)</span>",
            RegexOptions.IgnoreCase | RegexOptions.Singleline);

        private static readonly Regex CardMetaRegex = new Regex(
            @"<span\s+class=""card-meta"">(?<value>.*?)</span>",
            RegexOptions.IgnoreCase | RegexOptions.Singleline);

        private static readonly Regex SubItemRegex = new Regex(
            @"<li\s+class=""sub"">\s*<a\s+href=""(?<href>/sub/[^""]+)""[^>]*class=""sub-name""[^>]*>(?<name>.*?)</a>\s*<span\s+class=""sub-tags"">(?<tags>.*?)</span>\s*</li>",
            RegexOptions.IgnoreCase | RegexOptions.Singleline);

        private static readonly Regex EpisodeBlockRegex = new Regex(
            @"<details\s+class=""ep""[^>]*>(?<body>.*?)</details>",
            RegexOptions.IgnoreCase | RegexOptions.Singleline);

        private static readonly Regex EpisodeNumberRegex = new Regex(
            @"S(?<season>\d{1,2})E(?<episode>\d{1,3})",
            RegexOptions.IgnoreCase);

        private static readonly Regex BadgeRegex = new Regex(
            @"class=""badge\s+(?<kind>[a-z]+)""",
            RegexOptions.IgnoreCase);

        private static readonly Regex FormatRegex = new Regex(
            @"class=""fmt""[^>]*>(?<value>[^<]+)</span>",
            RegexOptions.IgnoreCase | RegexOptions.Singleline);

        private static readonly Regex SizeRegex = new Regex(
            @"class=""size""[^>]*>(?<value>[^<]+)</span>",
            RegexOptions.IgnoreCase | RegexOptions.Singleline);

        private static readonly Regex YearRegex = new Regex(@"(?:19|20)\d{2}");
        private static readonly Regex TagRegex = new Regex(@"<[^>]+>");
        private static readonly Regex SpaceRegex = new Regex(@"\s+");

        private static readonly HashSet<string> StopWords = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "the", "and", "for", "with", "from", "that", "this", "movie", "film", "series", "season", "episode",
            "1080p", "2160p", "720p", "bluray", "webrip", "webdl", "h264", "x264", "h265", "x265", "aac", "ddp5"
        };

        private readonly PluginConfiguration _config;
        private readonly ILogger _logger;
        private readonly CookieContainer _cookies = new CookieContainer();
        private readonly HttpClient _http;
        private readonly SemaphoreSlim _loginLock = new SemaphoreSlim(1, 1);
        private readonly ConcurrentDictionary<string, DateTime> _loginFailures = new ConcurrentDictionary<string, DateTime>();
        private volatile bool _loggedIn;

        public MwoClient(PluginConfiguration config, ILogger logger)
        {
            _config = config ?? new PluginConfiguration();
            _logger = logger;

            var timeout = Math.Max(3, Math.Min(60, _config.RequestTimeoutSeconds <= 0 ? 15 : _config.RequestTimeoutSeconds));
            var handler = new HttpClientHandler
            {
                AllowAutoRedirect = true,
                UseCookies = true,
                CookieContainer = _cookies,
                AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate
            };

            _http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(timeout) };
            _http.DefaultRequestHeaders.UserAgent.ParseAdd("Emby.MwoSubtitles/1.0 (+https://mwo.me)");
            _http.DefaultRequestHeaders.AcceptLanguage.Add(new StringWithQualityHeaderValue("zh-CN", 1.0));
            _http.DefaultRequestHeaders.AcceptLanguage.Add(new StringWithQualityHeaderValue("zh", 0.8));
            _http.DefaultRequestHeaders.AcceptLanguage.Add(new StringWithQualityHeaderValue("en", 0.5));
        }

        private string BaseUrl => (_config.SiteUrl ?? "https://mwo.me").Trim().TrimEnd('/');

        private void Debug(string message)
        {
            if (_config.VerboseLog)
            {
                _logger?.Info("[MWO] " + message);
            }
        }

        private void Info(string message)
        {
            _logger?.Info("[MWO] " + message);
        }

        private void Warn(string message)
        {
            _logger?.Warn("[MWO] " + message);
        }

        /// <summary>
        /// 使用配置中的账号登录。登录失败不阻断匿名搜索，只记录警告。
        /// </summary>
        private async Task EnsureLoginAsync(CancellationToken cancellationToken)
        {
            if (!_config.AutoLogin || string.IsNullOrWhiteSpace(_config.Username) || string.IsNullOrWhiteSpace(_config.Password))
            {
                return;
            }

            if (_loggedIn)
            {
                return;
            }

            var key = _config.Username + "|" + _config.SiteUrl;
            if (_loginFailures.TryGetValue(key, out var failedAt) && DateTime.UtcNow - failedAt < TimeSpan.FromMinutes(5))
            {
                return;
            }

            await _loginLock.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                if (_loggedIn)
                {
                    return;
                }

                var form = new FormUrlEncodedContent(new[]
                {
                    new KeyValuePair<string, string>("username", _config.Username),
                    new KeyValuePair<string, string>("password", _config.Password)
                });

                var response = await _http.PostAsync(BaseUrl + "/login", form, cancellationToken).ConfigureAwait(false);
                var body = await response.Content.ReadAsStringAsync().ConfigureAwait(false);

                // 登录成功后会重定向到个人页；若仍停留在登录页则说明凭据错误。
                var success = !body.Contains("用户名或密码不对") && body.Contains(_config.Username);
                if (!success)
                {
                    using (var meResponse = await _http.GetAsync(BaseUrl + "/me", cancellationToken).ConfigureAwait(false))
                    {
                        var me = await meResponse.Content.ReadAsStringAsync().ConfigureAwait(false);
                        success = me.Contains(_config.Username) && me.Contains("退出登录");
                    }
                }

                if (success)
                {
                    _loggedIn = true;
                    _loginFailures.TryRemove(key, out _);
                    Debug("登录成功，使用注册用户下载配额");
                }
                else
                {
                    _loginFailures[key] = DateTime.UtcNow;
                    Warn("登录失败，将使用匿名下载配额（不会记录密码）");
                }
            }
            catch (Exception ex)
            {
                _loginFailures[key] = DateTime.UtcNow;
                Warn("登录请求失败：" + ex.Message);
            }
            finally
            {
                _loginLock.Release();
            }
        }

        public async Task<IList<RemoteSubtitleInfo>> SearchAsync(SubtitleSearchRequest request, CancellationToken cancellationToken)
        {
            var results = new List<ScoredSubtitle>();
            if (request == null)
            {
                return new List<RemoteSubtitleInfo>();
            }

            try
            {
                await EnsureLoginAsync(cancellationToken).ConfigureAwait(false);

                var title = GetSearchTitle(request);
                if (string.IsNullOrWhiteSpace(title))
                {
                    Warn("无法从字幕请求中取得片名，跳过 MWO 搜索");
                    return results.Select(s => s.Info).ToList();
                }

                var queries = BuildQueries(title).Distinct(StringComparer.OrdinalIgnoreCase).Take(5).ToList();
                Debug("搜索片名：" + title + " | 关键词：" + string.Join(" / ", queries));

                var candidates = new Dictionary<string, TitleCandidate>(StringComparer.OrdinalIgnoreCase);
                foreach (var query in queries)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var html = await GetStringSafeAsync(BuildSearchUrl(query, request), cancellationToken).ConfigureAwait(false);
                    if (string.IsNullOrEmpty(html))
                    {
                        continue;
                    }

                    foreach (var card in ParseCards(html))
                    {
                        card.Score = ScoreTitle(card.SearchText, title, request.ProductionYear, GetImdbId(request), request.ContentType);
                        if (!candidates.TryGetValue(card.Href, out var existing) || card.Score > existing.Score)
                        {
                            candidates[card.Href] = card;
                        }
                    }
                }

                var topCandidates = candidates.Values
                    .OrderByDescending(c => c.Score)
                    .Take(12)
                    .ToList();

                var detailTasks = topCandidates.Select(async candidate =>
                {
                    try
                    {
                        var detailUrl = BaseUrl + candidate.Href + (candidate.Href.Contains("?") ? "&" : "?") + "lang=all";
                        var detailHtml = await GetStringSafeAsync(detailUrl, cancellationToken).ConfigureAwait(false);
                        return string.IsNullOrEmpty(detailHtml)
                            ? new List<RawSubtitle>()
                            : ParseDetail(detailHtml, candidate, request);
                    }
                    catch (Exception ex)
                    {
                        Debug("解析详情页失败 " + candidate.Href + ": " + ex.Message);
                        return new List<RawSubtitle>();
                    }
                });

                var parsed = await Task.WhenAll(detailTasks).ConfigureAwait(false);
                var allRawSubtitles = parsed.SelectMany(x => x).ToList();

                // 至少要有片名相似度、年份或 IMDb 之一支持，避免把搜索噪声当成字幕结果。
                var rawSubtitles = allRawSubtitles.Where(s => s.Score >= 35).ToList();
                if (rawSubtitles.Count == 0)
                {
                    rawSubtitles = allRawSubtitles.Where(s => s.Score > 0).Take(10).ToList();
                }

                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var sub in rawSubtitles)
                {
                    var language = ToEmbyLanguage(sub.LanguageKind, request.Language);
                    var key = sub.SubtitleId + "|" + language + "|" + sub.Format;
                    if (!seen.Add(key))
                    {
                        continue;
                    }

                    var score = sub.Score + LanguageRank(sub.LanguageKind, request.Language) * 5;
                    var info = new RemoteSubtitleInfo
                    {
                        Id = EncodeId(sub.SubtitleId, language, sub.Format, sub.FileName),
                        ProviderName = "MWO 中文字幕库",
                        Name = BuildDisplayName(sub, request),
                        Language = language,
                        Format = sub.Format,
                        Comment = "mwo.me · " + LanguageName(sub.LanguageKind) + " · " + sub.Size + " · " + sub.PageTitle
                    };

                    results.Add(new ScoredSubtitle { Info = info, Score = score });
                }

                var max = Math.Max(1, Math.Min(100, _config.MaxResults));
                return results
                    .OrderByDescending(s => s.Score)
                    .ThenBy(s => LanguageRank(s.Info.Comment, request.Language))
                    .Take(max)
                    .Select(s => s.Info)
                    .ToList();
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                Warn("搜索字幕时出错：" + ex.Message);
                return results.Select(s => s.Info).ToList();
            }
        }

        public async Task<SubtitleResponse> GetSubtitleAsync(string id, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var payload = DecodeId(id);
            if (payload == null || string.IsNullOrWhiteSpace(payload.SubtitleId))
            {
                throw new ArgumentException("无效的字幕 ID：" + id);
            }

            await EnsureLoginAsync(cancellationToken).ConfigureAwait(false);

            var url = BaseUrl + "/dl/" + Uri.EscapeDataString(payload.SubtitleId);
            using (var response = await _http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false))
            {
                var body = await response.Content.ReadAsByteArrayAsync().ConfigureAwait(false);

                if (!response.IsSuccessStatusCode)
                {
                    throw new InvalidOperationException("mwo.me 下载失败：HTTP " + (int)response.StatusCode);
                }

                var contentType = response.Content.Headers.ContentType?.MediaType ?? string.Empty;
                if (contentType.IndexOf("text/html", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    throw new InvalidOperationException("mwo.me 返回了网页而不是字幕，可能下载次数已用完或需要重新登录。");
                }

                if (body.Length == 0)
                {
                    throw new InvalidOperationException("mwo.me 返回了空字幕文件。");
                }

                var remaining = response.Headers.TryGetValues("x-download-remaining", out var values)
                    ? values.FirstOrDefault()
                    : null;
                Info("下载字幕 " + payload.FileName + "，剩余配额 " + (remaining ?? "未知"));

                return new SubtitleResponse
                {
                    Stream = new MemoryStream(body),
                    Format = string.IsNullOrWhiteSpace(payload.Format) ? "srt" : payload.Format,
                    Language = string.IsNullOrWhiteSpace(payload.Language) ? "zh-CN" : payload.Language
                };
            }
        }

        public void Dispose()
        {
            _http.Dispose();
            _loginLock.Dispose();
        }

        private async Task<string> GetStringSafeAsync(string url, CancellationToken cancellationToken)
        {
            try
            {
                using (var response = await _http.GetAsync(url, cancellationToken).ConfigureAwait(false))
                {
                    if (!response.IsSuccessStatusCode)
                    {
                        Debug("请求失败 " + url + " -> HTTP " + (int)response.StatusCode);
                        return null;
                    }

                    return await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                Debug("请求异常 " + url + ": " + ex.Message);
                return null;
            }
        }

        private string BuildSearchUrl(string query, SubtitleSearchRequest request)
        {
            // 始终用 all：站点 simp 过滤会直接排除没有简体字幕的影片，导致繁体/双语结果也一起消失。
            return BaseUrl + "/search?q=" + Uri.EscapeDataString(query) +
                   "&kind=" + (request.ContentType == VideoContentType.Episode ? "tv" : "movie") +
                   "&lang=all";
        }

        private static string GetSearchTitle(SubtitleSearchRequest request)
        {
            var title = !string.IsNullOrWhiteSpace(request.SeriesName) && request.ContentType == VideoContentType.Episode
                ? request.SeriesName
                : request.Name;

            if (string.IsNullOrWhiteSpace(title) && !string.IsNullOrWhiteSpace(request.MediaPath))
            {
                title = Path.GetFileNameWithoutExtension(request.MediaPath);
            }

            return CleanTitle(title);
        }

        private static string CleanTitle(string title)
        {
            if (string.IsNullOrWhiteSpace(title))
            {
                return null;
            }

            var value = WebUtility.HtmlDecode(title);
            value = Regex.Replace(value, @"\.(mkv|mp4|avi|mov|m4v|ts|wmv|flv|webm)$", string.Empty, RegexOptions.IgnoreCase);
            value = Regex.Replace(value, @"[\[\(](?:19|20)\d{2}[\]\)]", " ");
            value = Regex.Replace(value, @"[\[\(][^\]\)]{0,60}[\]\)]", " ");
            value = value.Replace('.', ' ').Replace('_', ' ').Replace('-', ' ');
            value = SpaceRegex.Replace(value, " ").Trim();
            return value;
        }

        private static IList<string> BuildQueries(string title)
        {
            var queries = new List<string>();
            if (string.IsNullOrWhiteSpace(title))
            {
                return queries;
            }

            void Add(string value)
            {
                if (string.IsNullOrWhiteSpace(value))
                {
                    return;
                }

                value = SpaceRegex.Replace(value.Trim(), " ");
                if (value.Length >= 2 && !queries.Any(q => string.Equals(q, value, StringComparison.OrdinalIgnoreCase)))
                {
                    queries.Add(value);
                }
            }

            Add(title);

            var tokens = Regex.Matches(title, @"[\u4e00-\u9fff]{2,}|[A-Za-z0-9]{2,}")
                .Cast<Match>()
                .Select(m => m.Value)
                .Where(t => t.Length >= 2 && !StopWords.Contains(t))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            foreach (var token in tokens.OrderByDescending(t => t.Length).Take(2))
            {
                Add(token);
                if (Regex.IsMatch(token, @"^[\u4e00-\u9fff]+$") && token.Length > 4)
                {
                    Add(token.Substring(0, 4));
                    Add(token.Substring(token.Length - 4));
                }
            }

            if (tokens.Count >= 2)
            {
                Add(string.Join(" ", tokens.Skip(Math.Max(0, tokens.Count - 2))));
            }

            return queries.Take(6).ToList();
        }

        private static IList<TitleCandidate> ParseCards(string html)
        {
            var list = new List<TitleCandidate>();
            foreach (Match match in CardRegex.Matches(html))
            {
                var href = WebUtility.HtmlDecode(match.Groups["href"].Value);
                var body = match.Groups["body"].Value;
                var zh = GetGroupValue(CardZhRegex, body);
                var en = GetGroupValue(CardEnRegex, body);
                var meta = StripTags(GetGroupValue(CardMetaRegex, body));

                var yearMatch = YearRegex.Match(meta);
                var year = yearMatch.Success ? int.Parse(yearMatch.Value) : (int?)null;

                list.Add(new TitleCandidate
                {
                    Href = href,
                    ChineseTitle = zh,
                    EnglishTitle = en,
                    Meta = meta,
                    Year = year,
                    IsTv = meta.Contains("剧集"),
                    SearchText = zh + " " + en + " " + meta
                });
            }

            return list;
        }

        private static IList<RawSubtitle> ParseDetail(string html, TitleCandidate candidate, SubtitleSearchRequest request)
        {
            var result = new List<RawSubtitle>();
            var pageTitle = StripTags(GetFirstRegexValue(html, @"<h1[^>]*>(?<v>.*?)</h1>"));
            var pageTitleClean = Regex.Replace(pageTitle, @"\s*中文字幕\s*$", string.Empty).Trim();
            var detailImdb = GetFirstRegexValue(html, @"imdb\.com/title/(?<v>tt\d+)");

            var blocks = EpisodeBlockRegex.Matches(html);
            if (blocks.Count > 0)
            {
                foreach (Match block in blocks)
                {
                    var body = block.Groups["body"].Value;
                    var number = EpisodeNumberRegex.Match(body);
                    var season = number.Success ? int.Parse(number.Groups["season"].Value) : 0;
                    var episode = number.Success ? int.Parse(number.Groups["episode"].Value) : 0;

                    // 精确匹配季集；站点没有对应季集时，保留该季字幕供用户判断。
                    var seasonOk = request.ParentIndexNumber == null || season == request.ParentIndexNumber || season == 0;
                    var episodeOk = request.IndexNumber == null || episode == request.IndexNumber || episode == 0;
                    if (!seasonOk || !episodeOk)
                    {
                        continue;
                    }

                    result.AddRange(ParseSubItems(body, candidate, request, pageTitleClean, detailImdb, season, episode));
                }
            }
            else
            {
                result.AddRange(ParseSubItems(html, candidate, request, pageTitleClean, detailImdb, 0, 0));
            }

            return result;
        }

        private static IList<RawSubtitle> ParseSubItems(string html, TitleCandidate candidate, SubtitleSearchRequest request,
            string pageTitle, string detailImdb, int season, int episode)
        {
            var result = new List<RawSubtitle>();
            var filenameNumber = EpisodeNumberRegex.Match(candidate?.EnglishTitle ?? string.Empty);

            foreach (Match match in SubItemRegex.Matches(html))
            {
                var subId = WebUtility.HtmlDecode(match.Groups["href"].Value).Replace("/sub/", string.Empty);
                var fileName = WebUtility.HtmlDecode(match.Groups["name"].Value).Trim();
                var tags = match.Groups["tags"].Value;

                var badge = BadgeRegex.Match(tags);
                var languageKind = badge.Success ? badge.Groups["kind"].Value.ToLowerInvariant() : "unknown";
                var formatMatch = FormatRegex.Match(tags);
                var format = formatMatch.Success ? formatMatch.Groups["value"].Value.Trim().ToLowerInvariant() : "srt";
                if (format != "srt" && format != "ass" && format != "ssa")
                {
                    continue;
                }

                var sizeMatch = SizeRegex.Match(tags);
                var size = sizeMatch.Success ? sizeMatch.Groups["value"].Value.Trim() : string.Empty;

                var fileNumber = EpisodeNumberRegex.Match(fileName);
                var fileSeason = fileNumber.Success ? int.Parse(fileNumber.Groups["season"].Value) : season;
                var fileEpisode = fileNumber.Success ? int.Parse(fileNumber.Groups["episode"].Value) : episode;
                if (fileSeason == 0 && fileEpisode == 0 && filenameNumber.Success)
                {
                    fileSeason = int.Parse(filenameNumber.Groups["season"].Value);
                    fileEpisode = int.Parse(filenameNumber.Groups["episode"].Value);
                }

                var score = candidate?.Score ?? 0;
                if (request.ContentType == VideoContentType.Episode &&
                    request.IndexNumber != null && fileEpisode == request.IndexNumber)
                {
                    score += 20;
                }

                if (request.ContentType == VideoContentType.Movie && candidate != null && candidate.IsTv)
                {
                    score -= 30;
                }

                if (!string.IsNullOrEmpty(detailImdb) && detailImdb == GetImdbId(request))
                {
                    score += 30;
                }

                result.Add(new RawSubtitle
                {
                    SubtitleId = subId,
                    FileName = fileName,
                    LanguageKind = languageKind,
                    Format = format,
                    Size = size,
                    PageTitle = string.IsNullOrEmpty(pageTitle) ? candidate?.ChineseTitle : pageTitle,
                    Season = fileSeason,
                    Episode = fileEpisode,
                    Score = score
                });
            }

            return result;
        }

        private static string BuildDisplayName(RawSubtitle sub, SubtitleSearchRequest request)
        {
            var parts = new List<string> { "[" + LanguageName(sub.LanguageKind) + " " + sub.Format.ToUpperInvariant() + "]" };
            if (sub.Season > 0 || sub.Episode > 0)
            {
                parts.Add("S" + sub.Season.ToString("00") + "E" + sub.Episode.ToString("00"));
            }

            parts.Add(sub.FileName);
            return string.Join(" ", parts);
        }

        private static int ScoreTitle(string candidateTitle, string wantedTitle, int? year, string imdbId, VideoContentType contentType)
        {
            if (string.IsNullOrWhiteSpace(candidateTitle))
            {
                return 0;
            }

            var a = Normalize(candidateTitle);
            var b = Normalize(wantedTitle);
            var score = 0;

            if (a == b)
            {
                score += 100;
            }
            else if (a.Contains(b) || b.Contains(a))
            {
                score += 60;
            }
            else
            {
                var tokens = b.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries)
                    .Where(t => t.Length >= 2 && !StopWords.Contains(t))
                    .ToList();
                var overlap = tokens.Count(t => a.Contains(t));
                score += overlap * 15;

                // 中文译名经常不同（例如 Emby 叫“北欧人”，站点叫“北方人”），按汉字重合度补偿。
                var wantedChars = new HashSet<char>(b.Where(c => c >= '\u4e00' && c <= '\u9fff'));
                if (wantedChars.Count > 0)
                {
                    var common = wantedChars.Count(c => a.IndexOf(c) >= 0);
                    score += (int)(30.0 * common / wantedChars.Count);
                }
            }

            if (contentType == VideoContentType.Movie && candidateTitle.Contains("剧集"))
            {
                score -= 30;
            }
            else if (contentType == VideoContentType.Episode && candidateTitle.Contains("电影"))
            {
                score -= 30;
            }

            if (year != null && YearRegex.IsMatch(candidateTitle))
            {
                score += int.Parse(YearRegex.Match(candidateTitle).Value) == year.Value ? 20 : -20;
            }

            if (!string.IsNullOrEmpty(imdbId) && candidateTitle.IndexOf(imdbId, StringComparison.OrdinalIgnoreCase) >= 0)
            {
                score += 40;
            }

            return score;
        }

        private static string Normalize(string value)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return string.Empty;
            }

            var cleaned = CleanTitle(value) ?? string.Empty;
            var sb = new StringBuilder();
            foreach (var c in cleaned.ToLowerInvariant())
            {
                if (char.IsLetterOrDigit(c))
                {
                    sb.Append(c);
                }
                else
                {
                    sb.Append(' ');
                }
            }

            return SpaceRegex.Replace(sb.ToString(), " ").Trim();
        }

        private static string GetImdbId(SubtitleSearchRequest request)
        {
            if (request.ProviderIds == null)
            {
                return null;
            }

            foreach (var pair in request.ProviderIds)
            {
                if (string.Equals(pair.Key, "Imdb", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(pair.Value))
                {
                    return pair.Value;
                }
            }

            return null;
        }

        private static string GetGroupValue(Regex regex, string html)
        {
            var match = regex.Match(html);
            return match.Success ? WebUtility.HtmlDecode(match.Groups["value"].Value) : string.Empty;
        }

        private static string GetFirstRegexValue(string html, string pattern)
        {
            var match = Regex.Match(html, pattern, RegexOptions.IgnoreCase | RegexOptions.Singleline);
            return match.Success ? WebUtility.HtmlDecode(match.Groups["v"].Value) : string.Empty;
        }

        private static string StripTags(string html)
        {
            return string.IsNullOrEmpty(html) ? string.Empty : SpaceRegex.Replace(WebUtility.HtmlDecode(TagRegex.Replace(html, " ")), " ").Trim();
        }

        private static string ToEmbyLanguage(string kind, string requestedLanguage)
        {
            if (string.Equals(kind, "en", StringComparison.OrdinalIgnoreCase))
            {
                return "en";
            }

            if (!string.IsNullOrWhiteSpace(requestedLanguage) &&
                (requestedLanguage.StartsWith("zh", StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(requestedLanguage, "chi", StringComparison.OrdinalIgnoreCase)))
            {
                return requestedLanguage;
            }

            return string.Equals(kind, "trad", StringComparison.OrdinalIgnoreCase) ? "zh-TW" : "zh-CN";
        }

        private static int LanguageRank(string kindOrComment, string requestedLanguage)
        {
            var value = (kindOrComment ?? string.Empty).ToLowerInvariant();
            var english = !string.IsNullOrWhiteSpace(requestedLanguage) && requestedLanguage.StartsWith("en", StringComparison.OrdinalIgnoreCase);

            if (value.Contains("badge bi") || value.Contains("双语") || value.Contains("bi "))
            {
                return english ? 3 : 1;
            }

            if (value.Contains("badge en") || value.Contains("英文") || value.Contains(" en "))
            {
                return english ? 0 : 4;
            }

            if (value.Contains("badge trad") || value.Contains("繁体"))
            {
                return 2;
            }

            return 0;
        }

        private static string LanguageName(string kind)
        {
            switch ((kind ?? string.Empty).ToLowerInvariant())
            {
                case "trad": return "繁体";
                case "bi": return "简英双语";
                case "en": return "英文";
                case "simp": return "简体";
                default: return "中文";
            }
        }

        private static string EncodeId(string subtitleId, string language, string format, string fileName)
        {
            var raw = string.Join("\u001f", "v1", subtitleId, language ?? string.Empty, format ?? string.Empty, fileName ?? string.Empty);
            var bytes = Encoding.UTF8.GetBytes(raw);
            return Convert.ToBase64String(bytes)
                .TrimEnd('=')
                .Replace('+', '-')
                .Replace('/', '_');
        }

        private static IdPayload DecodeId(string id)
        {
            try
            {
                var base64 = (id ?? string.Empty).Replace('-', '+').Replace('_', '/');
                while (base64.Length % 4 != 0)
                {
                    base64 += "=";
                }

                var raw = Encoding.UTF8.GetString(Convert.FromBase64String(base64));
                var parts = raw.Split(new[] { '\u001f' }, StringSplitOptions.None);
                if (parts.Length < 5 || parts[0] != "v1")
                {
                    return null;
                }

                return new IdPayload
                {
                    SubtitleId = parts[1],
                    Language = parts[2],
                    Format = parts[3],
                    FileName = parts[4]
                };
            }
            catch
            {
                return null;
            }
        }

        private sealed class TitleCandidate
        {
            public string Href { get; set; }
            public string ChineseTitle { get; set; }
            public string EnglishTitle { get; set; }
            public string Meta { get; set; }
            public int? Year { get; set; }
            public bool IsTv { get; set; }
            public string SearchText { get; set; }
            public int Score { get; set; }
        }

        private sealed class RawSubtitle
        {
            public string SubtitleId { get; set; }
            public string FileName { get; set; }
            public string LanguageKind { get; set; }
            public string Format { get; set; }
            public string Size { get; set; }
            public string PageTitle { get; set; }
            public int Season { get; set; }
            public int Episode { get; set; }
            public int Score { get; set; }
        }

        private sealed class ScoredSubtitle
        {
            public RemoteSubtitleInfo Info { get; set; }
            public int Score { get; set; }
        }

        private sealed class IdPayload
        {
            public string SubtitleId { get; set; }
            public string Language { get; set; }
            public string Format { get; set; }
            public string FileName { get; set; }
        }
    }
}
