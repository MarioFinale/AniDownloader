using System.Text.RegularExpressions;

namespace AniDownloaderTerminal
{
    public partial class OnlineEpisodeElement
    {
        public string ViewUrl { get; }
        public string TorrentUrl { get; }
        public string Hash { get; }
        public int Id { get; }
        public string Name { get; }
        public string Category { get; }
        public decimal SizeMiB { get; }
        public string ProbableRes { get; }
        /// <summary>
        /// Publish date parsed from the Nyaa item, used for age checks and the quality override.
        /// Null when the date could not be parsed.
        /// </summary>
        public DateTime? PublishDate { get; private set; }
        public int Seeders { get; }

        private int? _ProbableEpNumber;
        public int? ProbableEpNumber { get { return _ProbableEpNumber; } }
        public Lang ProbableLang { get; set; }
        private bool _IsAnime;
        public bool IsAnime { get { return _IsAnime; } }
        private bool _IsTooOld;
        public bool IsTooOld { get { return _IsTooOld; } }
        private bool _IsTooNew;
        public bool IsTooNew { get { return _IsTooNew; } }
        public bool TooFewSeeders { get { return _TooFewSeeders; } }
        private readonly bool _TooFewSeeders;

        [GeneratedRegex("<pubDate>(.+)<\\/pubDate>[\\s\\S]+?CDATA.+?#(\\d{1,8}) \\| (.+?)<\\/a\\> \\| (.+?) \\| (.+?) \\| (.+?)\\]")]
        private static partial Regex NyaaCDATARegex();
        [GeneratedRegex("\\<nyaa\\:seeders\\>(\\d+)\\<\\/nyaa\\:seeders\\>")]
        private static partial Regex NyaaSeedersRegex();
        [GeneratedRegex(@"\b(?:4[kK]|2160[pi]?|2[kK]|1440[pi]?|1080[pi]?|720[pi]?|480[pi]?|360[pi]?|240[pi]?)\b", RegexOptions.IgnoreCase)]
        private static partial Regex ResolutionRegex();
        [GeneratedRegex(", (\\d{1,2}) (\\w{3,4}) (\\d{4})")]
        private static partial Regex DateRegex();
        [GeneratedRegex(@"(?:s\d{1,2} *ep| *e| | - |s\d{1,2}e)[ _-]*(\d{1,2})|(\d{1,2}) of \d{1,2}|^[\D ]+ (\d{1,2})(?:$|\.\D{1,3}$)", RegexOptions.IgnoreCase | RegexOptions.Singleline, "en-001")]
        private static partial Regex EpisodeNumberRegex();
        [GeneratedRegex(@"[^\w]eng\w*|english")]
        private static partial Regex EngLangRegex();
        [GeneratedRegex("<pubDate>(.+)<\\/pubDate>[\\s\\S]+?CDATA.+?#(\\d{1,8}) \\| (.+?)<\\/a\\> \\| (.+?) \\| (.+?) \\| (.+?)\\]")]
        private static partial Regex OnlineEpisodesRegex();
        [GeneratedRegex("id=\"torrent-description\">(.*?)<\\/div>", RegexOptions.Singleline)]
        private static partial Regex NyaaDescriptionRegex();
        [GeneratedRegex("[^\\w]eng[^\\w]|english", RegexOptions.IgnoreCase, "en-001")]
        private static partial Regex NyaaEnglishLangDescriptionRegex();


        public OnlineEpisodeElement(string webCode)
        {
            Match match = NyaaCDATARegex().Match(webCode);

            if (!match.Success)
                throw new InvalidDataException("Input string does not match nyaa.si cdata description format.");

            Id = int.Parse(match.Groups[2].Value.Trim());
            Name = match.Groups[3].Value.Trim().Replace("_", " "); //Treat underscores like spaces. Some uploads are like that.
            string sizeStr = match.Groups[4].Value.Trim();
            SizeMiB = Global.ParseFileSize(sizeStr);
            Seeders = ParseSeeders(webCode);
            Category = match.Groups[5].Value.Trim();
            Hash = match.Groups[6].Value.Trim();

            ViewUrl = $"https://nyaa.si/view/{Id}";
            TorrentUrl = $"https://nyaa.si/download/{Id}.torrent";
            ProbableLang = Lang.Undefined;
            ProbableRes = DetermineResolution(Name);
            _IsTooOld = _TooFewSeeders = false;
            _TooFewSeeders = Settings.TooFewSeeders >= Seeders;
            SetAgeFromPubDate(match.Groups[1].Value.Trim());
            SetEpisodeNumber(Name);
            DetermineLanguage();
        }

        private static int ParseSeeders(string webcode) {
            Match match = NyaaSeedersRegex().Match(webcode);
            if (match.Success) { 
                string seedersString = match.Groups[1].Value.Trim();
                return int.Parse(seedersString);
            }
            return 0;
        }

        private string DetermineResolution(string content)
        {
            Match resMatch = ResolutionRegex().Match(content);
            if (resMatch.Success)
            {
                return NormalizeResolutionToken(resMatch.Value);
            }
            // Title did not state a resolution. Use size as a rough stand-in.
            return SizeMiB > 500 ? "1080p" : "720p";
        }

        /// <summary>
        /// Maps a raw resolution token from a title (e.g. "2160p", "4K", "720i") to one of the
        /// standard quality tiers used by the minimum-quality setting.
        /// </summary>
        private static string NormalizeResolutionToken(string token)
        {
            string lower = token.Trim().ToLowerInvariant();
            if (lower.Contains("4k") || lower.Contains("2160")) return "4K";
            if (lower.Contains("2k") || lower.Contains("1440")) return "2K";
            if (lower.Contains("1080")) return "1080p";
            if (lower.Contains("720")) return "720p";
            if (lower.Contains("480")) return "480p";
            if (lower.Contains("360") || lower.Contains("240")) return "<480p";
            return "720p";
        }


        private void SetAgeFromPubDate(string pubdate)
        {
            Match dateMatch = DateRegex().Match(pubdate);
            if (dateMatch.Success)
            {
                int day = int.Parse(dateMatch.Groups[1].Value);
                int month = MonthToNumber(dateMatch.Groups[2].Value.ToLowerInvariant());
                int year = int.Parse(dateMatch.Groups[3].Value);
                DateTime episodeDate = new(year, month, day);
                PublishDate = episodeDate;
                TimeSpan ageSpan = DateTime.Now - episodeDate;
                _IsTooOld = ageSpan > TimeSpan.FromDays(Settings.TooOldDays);
                _IsTooNew = ageSpan < TimeSpan.FromMinutes(Settings.TooNewMinutes);
            }
        }

        private static int MonthToNumber(string month)
        => month switch
        {
            "jan" => 1,
            "feb" => 2,
            "mar" => 3,
            "apr" => 4,
            "may" => 5,
            "jun" => 6,
            "jul" => 7,
            "aug" => 8,
            "sep" => 9,
            "oct" => 10,
            "nov" => 11,
            "dec" => 12,
            _ => 1 
        };

        private void SetEpisodeNumber(String content)
        {

            _ProbableEpNumber = GetEpNumberFromString(content);
           
        }

        public static int? GetEpNumberFromString(String str)
        {
            var epMatch = EpisodeNumberRegex().Match(str);
            if (!epMatch.Success) return null;
            if (epMatch.Groups[1].Success) return int.Parse(epMatch.Groups[1].Value);
            if (epMatch.Groups[2].Success) return int.Parse(epMatch.Groups[2].Value);
            if (epMatch.Groups[3].Success) return int.Parse(epMatch.Groups[3].Value);
            return null;
        }

        private void DetermineLanguage()
        {
            _IsAnime = Category.Contains("Anime");
            if (_IsAnime && !Category.Contains("Anime - Raw"))
            {
                string nameLower = Name.ToLowerInvariant();
                bool isCustom = Regex.IsMatch(nameLower, Settings.CustomLanguageNameRegex);
                bool isSecondary = Regex.IsMatch(nameLower, Settings.SecondaryLanguageNameRegex);
                bool isEnglish = EngLangRegex().IsMatch(nameLower);

                if (isCustom && isEnglish) ProbableLang = Lang.CustomAndEng;
                else if (isCustom) ProbableLang = Lang.Custom;
                else if (isSecondary && isEnglish) ProbableLang = Lang.SecondaryAndEng;
                else if (isSecondary) ProbableLang = Lang.Secondary;
                else if (isEnglish) ProbableLang = Lang.Eng;
            }
            else if (_IsAnime) ProbableLang = Lang.RAW;
        }

        public void AddEpisodeNumberOffset(int Offset) {

            _ProbableEpNumber += Offset; 
        }

        public static string[] GetOnlineEpisodesListFromContent(string content)
        {
            MatchCollection matches = OnlineEpisodesRegex().Matches(content);
            return [.. matches.Select(i => i.Value)];
        }

        public Lang GetProbableLanguage()
        {
            string pageText = Global.GetWebStringFromUrlNonAsync(ViewUrl);
            Match descriptionMatch = NyaaDescriptionRegex().Match(pageText);
            Lang resultLang = Lang.Undefined;

            if (descriptionMatch.Success)
            {
                string description = Name + " " + descriptionMatch.Groups[1].Value;

                bool isCustom = Regex.Match(description, Settings.CustomLanguageDescriptionRegex, RegexOptions.IgnoreCase).Success;
                bool isSecondary = Regex.Match(description, Settings.SecondaryLanguageDescriptionRegex, RegexOptions.IgnoreCase).Success;
                bool isEnglish = NyaaEnglishLangDescriptionRegex().Match(description).Success;

                if (isCustom && isEnglish)
                {
                    resultLang = Lang.CustomAndEng;
                }
                else if (isCustom)
                {
                    resultLang = Lang.Custom;
                }
                else if (isSecondary && isEnglish)
                {
                    resultLang = Lang.SecondaryAndEng;
                }
                else if (isSecondary)
                {
                    resultLang = Lang.Secondary;
                }
                else if (isEnglish)
                {
                    resultLang = Lang.Eng;
                }
            }

            return resultLang;
        }
    }

}

