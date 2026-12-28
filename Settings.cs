namespace AniDownloaderTerminal
{
    public class Settings
    {
        public static ulong MaxFileSizeMb { get => _MaxFileSizeMb; set => _MaxFileSizeMb = value; }
        static ulong _MaxFileSizeMb = 4000;

        public static ulong RPSDelayMs { get => _RPSDelayMs; set => _RPSDelayMs = value; }
        static ulong _RPSDelayMs = 1500;
        public static int TooFewSeeders { get => _TooFewSeeders; set => _TooFewSeeders = value; }
        static int _TooFewSeeders = 1;

        public static ulong TooOldDays { get => _TooOldDays; set => _TooOldDays = value; }
        static ulong _TooOldDays = 60;

        public static ulong TooNewMinutes { get => _TooNewMinutes; set => _TooNewMinutes = value; }
        static ulong _TooNewMinutes = 120;

        /// <summary>
        /// Minimum video quality accepted for new downloads.
        /// Candidates below this tier are skipped unless the quality override hours condition is met.
        /// Allowed values: "<480p", "480p", "720p", "1080p", "2K", "4K". Default is 1080p.
        /// </summary>
        public static string MinimumDownloadQuality { get => _MinimumDownloadQuality; set => _MinimumDownloadQuality = value; }
        static string _MinimumDownloadQuality = "1080p";

        /// <summary>
        /// Hours to wait before accepting a release below MinimumDownloadQuality.
        /// If the newest candidate for an episode is older than this many hours and no release
        /// that meets the minimum quality has appeared, the best available candidate is downloaded anyway.
        /// Set to 0 to disable the override (never download below the minimum quality).
        /// </summary>
        public static ulong QualityOverrideHours { get => _QualityOverrideHours; set => _QualityOverrideHours = value; }
        static ulong _QualityOverrideHours = 24;

        public static ulong SeedingTimeHours { get => _SeedingTimeHours; set => _SeedingTimeHours = value;}
        static ulong _SeedingTimeHours = 12;

        public static int WebserverPort { get => _WebserverPort; set => _WebserverPort = value; }
        static int _WebserverPort = 8080;

        public static double SeedingRatio { get => _SeedingRatio; set => _SeedingRatio = value; }
        static double _SeedingRatio = 1;

        public static bool UseRatio { get => _UseRatio; set => _UseRatio = value; }
        static bool _UseRatio = true;

        public static bool ExcludeBatchReleases { get => _ExcludeBatchReleases; set => _ExcludeBatchReleases = value; }
        static bool _ExcludeBatchReleases = true;

        public static bool EnableWebServer { get => _EnableWebServer; set => _EnableWebServer = value; }
        static bool _EnableWebServer = true;

        public static bool UseTranscodingHWAccel { get => _UseTranscodingHWAccel; set => _UseTranscodingHWAccel = value; }
        static bool _UseTranscodingHWAccel = true;

        public static bool UseCustomLanguage { get => _UseCustomLanguage; set => _UseCustomLanguage = value; }
        static bool _UseCustomLanguage = true;

        /// <summary>
        /// When true, if no release matching the preferred language is found for an episode,
        /// a release matching the secondary language regex is accepted instead.
        /// The preferred language is Custom (when UseCustomLanguage is true) or English.
        /// </summary>
        public static bool UseSecondaryLanguageWhenNoPreferred { get => _UseSecondaryLanguageWhenNoPreferred; set => _UseSecondaryLanguageWhenNoPreferred = value; }
        static bool _UseSecondaryLanguageWhenNoPreferred = false;

        /// <summary>
        /// Number of days that must pass after the newest secondary-language release
        /// before it is accepted when no preferred-language candidate exists.
        /// A value of 0 means accept a secondary-language release immediately
        /// (when UseSecondaryLanguageWhenNoPreferred is true).
        /// </summary>
        public static ulong SecondaryLanguageDelayDays { get => _SecondaryLanguageDelayDays; set => _SecondaryLanguageDelayDays = value; }
        static ulong _SecondaryLanguageDelayDays = 0;

        public static string ListeningIP { get => _ListeningIP; set => _ListeningIP = value; }
        static string _ListeningIP = "127.0.0.1";

        public static string DefaultPath { get => _DefaultPath; set => _DefaultPath = value; }      
        static string _DefaultPath = "/";

        public static string NeedsConvertFileName { get => _NeedsConvertFileName; set => _NeedsConvertFileName = value; }
        static string _NeedsConvertFileName = ".needsConvert";

        /// <summary>
        /// When true, the periodic series scan looks for existing video files that are not already
        /// in the preferred codec and queues them for re-encoding. Verification markers are written
        /// only for files that match the preferred codec. When false, the library scan is skipped
        /// entirely (no probe, no markers written for existing files). Newly downloaded episodes
        /// are still transcoded with the configured ffmpeg arguments.
        /// </summary>
        public static bool EnableExistingVideoScanAndOptimize { get => _EnableExistingVideoScanAndOptimize; set => _EnableExistingVideoScanAndOptimize = value; }
        static bool _EnableExistingVideoScanAndOptimize = true;

        /// <summary>
        /// When true, during the usual series scan, series whose local files follow the recognized
        /// naming pattern (episode numbers successfully parsed from file names) are checked for
        /// gaps between the lowest and highest episode number. Missing episodes are searched for
        /// specifically, applying all usual filters except the "episode too old" age check.
        /// </summary>
        public static bool EnableMissingEpisodeSearch { get => _EnableMissingEpisodeSearch; set => _EnableMissingEpisodeSearch = value; }
        static bool _EnableMissingEpisodeSearch = false;

        /// <summary>
        /// When true, during the usual series scan, recognized episode files are probed with ffprobe.
        /// Corrupted files are moved into a ".quarantined" folder inside the series directory and the
        /// episode is searched for again (same filters as missing-episode search, except too-old).
        /// </summary>
        public static bool EnableCorruptedFileQuarantineAndRedownload { get => _EnableCorruptedFileQuarantineAndRedownload; set => _EnableCorruptedFileQuarantineAndRedownload = value; }
        static bool _EnableCorruptedFileQuarantineAndRedownload = false;

        /// <summary>
        /// When true, the missing-episode search and corrupted-file quarantine (if those features
        /// are themselves enabled) also run on series folders discovered under SearchPaths during
        /// the unpreferred-codec / need-convert scan. Folders are treated as series with offset 0
        /// and an empty filter.
        /// </summary>
        public static bool EnableMissingAndCorruptedScanOnSearchPaths { get => _EnableMissingAndCorruptedScanOnSearchPaths; set => _EnableMissingAndCorruptedScanOnSearchPaths = value; }
        static bool _EnableMissingAndCorruptedScanOnSearchPaths = false;

        /// <summary>
        /// When true, after a successful encode (and optional MKV optimization), subtitle streams
        /// present in the output file are extracted to individual external files next to the video.
        /// Files are named {basename}.{language}.{extension} (e.g. Episode 01.eng.ass).
        /// Extraction failures are logged but do not fail the encode or delete the video.
        /// Default is false.
        /// </summary>
        public static bool ExtractSubtitlesAfterEncode { get => _ExtractSubtitlesAfterEncode; set => _ExtractSubtitlesAfterEncode = value; }
        static bool _ExtractSubtitlesAfterEncode = false;

        /// <summary>
        /// Codec considered already optimized by the library scanner and by post-encode verification.
        /// "h264" (most compatible) or "hevc" (H.265, smaller files). The value must match the
        /// codec produced by OutputTranscodeCommandLineArguments (libx264 vs libx265 / hevc).
        /// </summary>
        public static string PreferredVideoCodec { get => _PreferredVideoCodec; set => _PreferredVideoCodec = value; }
        static string _PreferredVideoCodec = "h264";

        /// <summary>
        /// Preferred output container for encoded files. "mkv" or "mp4".
        /// The final episode file uses this extension, and ffmpeg is told to mux into the matching format
        /// when the transcode arguments do not already specify a container.
        /// Default is "mkv" (better subtitle and attachment support).
        /// </summary>
        public static string PreferredContainer { get => _PreferredContainer; set => _PreferredContainer = value; }
        static string _PreferredContainer = "mkv";

        /// <summary>
        /// Returns the preferred container extension including the leading dot (".mkv" or ".mp4").
        /// Falls back to ".mkv" for any unrecognized value.
        /// </summary>
        public static string GetPreferredContainerExtension()
        {
            string normalized = (_PreferredContainer ?? "mkv").Trim().ToLowerInvariant();
            if (normalized == "mp4")
                return ".mp4";
            return ".mkv";
        }

        /// <summary>
        /// Suffix appended to a video filename to form its verification marker
        /// (e.g. "Series 01.mkv" → "Series 01.mkv.h264ok"). The marker stores
        /// size + UTC mtime + codec so we can skip re-probing files that have not changed
        /// and that still match the preferred codec.
        /// </summary>
        public static string VerifiedH264MarkerSuffix { get => _VerifiedH264MarkerSuffix; set => _VerifiedH264MarkerSuffix = value; }
        static string _VerifiedH264MarkerSuffix = ".h264ok";

        /// <summary>
        /// File name written inside each episode .temp folder to claim encoding work
        /// across multiple machines (main instance + remote workers).
        /// </summary>
        public static string WorkerClaimFileName { get => _WorkerClaimFileName; set => _WorkerClaimFileName = value; }
        static string _WorkerClaimFileName = "worker.claim";

        /// <summary>
        /// Seconds without a heartbeat before a worker.claim is considered stale and
        /// may be taken by another machine. Keep this above the worker heartbeat interval.
        /// </summary>
        public static int WorkerClaimStaleSeconds { get => _WorkerClaimStaleSeconds; set => _WorkerClaimStaleSeconds = value; }
        static int _WorkerClaimStaleSeconds = 180;

        /// <summary>
        /// Optional fixed worker id. When empty, hostname-pid is used automatically.
        /// Set this on remote encoder machines for clearer status display.
        /// </summary>
        public static string WorkerId { get => _WorkerId; set => _WorkerId = value; }
        static string _WorkerId = "";

        /// <summary>
        /// How often (ms) a remote encoder worker scans for pending encode work.
        /// </summary>
        public static int WorkerScanIntervalMs { get => _WorkerScanIntervalMs; set => _WorkerScanIntervalMs = value; }
        static int _WorkerScanIntervalMs = 15000;

        /// <summary>
        /// How often (ms) the main instance re-reads worker.claim files from disk
        /// to refresh remote encode progress in the status table. The UI itself
        /// still repaints much more often; only the filesystem scan is throttled.
        /// </summary>
        public static int WorkerClaimRefreshMs { get => _WorkerClaimRefreshMs; set => _WorkerClaimRefreshMs = value; }
        static int _WorkerClaimRefreshMs = 2000;

        public static string[] SearchPaths { get => _SearchPaths; set => _SearchPaths = value; }
        static string[] _SearchPaths = ["/"];

        public static string UncensoredEpisodeRegex { get => _UncensoredEpisodeRegex; set => _UncensoredEpisodeRegex = value; }
        static string _UncensoredEpisodeRegex = "[Uu]ncensored|[Ss]in *[Cc]ensura";

        public static string CustomLanguageNameRegex { get => _CustomLanguageNameRegex; set => _CustomLanguageNameRegex = value; }
        static string _CustomLanguageNameRegex = @"[^\w]esp[^\w]|spa[^\w]| es[^\w]|[Ee]spañol|[Ss]panish";

        public static string CustomLanguageDescriptionRegex { get => _CustomLanguageDescriptionRegex; set => _CustomLanguageDescriptionRegex = value; }
        static string _CustomLanguageDescriptionRegex = @"[^\w]esp[^\w]|spa[^\w]| es[^\w]|[Ee]spañol|[Ss]panish";

        /// <summary>
        /// Regex matched against the release name to detect the secondary language.
        /// Used only when UseSecondaryLanguageWhenNoPreferred is true and no preferred-language release exists.
        /// </summary>
        public static string SecondaryLanguageNameRegex { get => _SecondaryLanguageNameRegex; set => _SecondaryLanguageNameRegex = value; }
        static string _SecondaryLanguageNameRegex = @"[^\w]jap[^\w]|jpn[^\w]|[Jj]apanese|[Jj]aponés";

        /// <summary>
        /// Regex matched against the release name plus Nyaa description to detect the secondary language.
        /// </summary>
        public static string SecondaryLanguageDescriptionRegex { get => _SecondaryLanguageDescriptionRegex; set => _SecondaryLanguageDescriptionRegex = value; }
        static string _SecondaryLanguageDescriptionRegex = @"[^\w]jap[^\w]|jpn[^\w]|[Jj]apanese|[Jj]aponés";

        public static string OutputTranscodeCommandLineArguments { get => _OutputTranscodeCommandLineArguments; set => _OutputTranscodeCommandLineArguments = value; }
        static string _OutputTranscodeCommandLineArguments = "-map 0:V -map 0:a? -map 0:s? -map 0:t? -c:t copy -disposition:s:0 default -scodec copy -c:a aac -ac 2 -b:a 320k -vcodec libx264 -crf 25 -preset slow -colorspace bt709 -color_primaries bt709 -color_trc bt709 -color_range tv -tune fastdecode -pix_fmt yuv420p -vf \"crop=trunc(iw/2)*2:trunc(ih/2)*2\"";
        public static string UserName { get => _UserName; set => _UserName = value; }
        static string _UserName = "admin";
        public static string Password { get => _Password; set => _Password = value; }
        static string _Password = "changeme";

        public static string AnilistEndPointUri { get => _AnilistEndPointUri; }
        static string _AnilistEndPointUri = "https://graphql.anilist.co";

        public static HashSet<string> ValidExtensions { get => _ValidExtensions; set => _ValidExtensions = value; }
        static HashSet<string> _ValidExtensions = new(StringComparer.OrdinalIgnoreCase) { ".mkv", ".mp4" };




        private bool InvalidSettings = false;

        private readonly Dictionary<string, DateTime> LastWriteTimes = [];

        public void Init() {
            LoadAndValidateSettingsFile();

            bool SettingsWatcher()
            {
                if (HasFileBeenModified(Global.SettingsPath))
                {
                    LoadAndValidateSettingsFile();
                    Global.CurrentOpsQueue.Enqueue("Loaded new settings.");
                }
                return true;
            };
            Global.TaskAdmin.NewTask("SettingsWatcher", "Settings", SettingsWatcher, 5000, true);
        }

        public void LoadAndValidateSettingsFile()
        {
            try
            {
                if (!File.Exists(Global.SettingsPath)) File.Create(Global.SettingsPath).Close();
                Dictionary<string, string> settingValues = File.ReadLines(Global.SettingsPath)
                           .Where(x => !string.IsNullOrWhiteSpace(x))
                           .Select(line => line.Split('=', 2, StringSplitOptions.None).Select(part => part.Trim()).ToArray())
                           .Where(parts => parts.Length == 2)
                           .ToDictionary(parts => parts[0], parts => parts[1]);

                TryUpdateSetting(settingValues, "MaxFileSizeMb", ref _MaxFileSizeMb);
                TryUpdateSetting(settingValues, "RPSDelayMs", ref _RPSDelayMs);
                TryUpdateSetting(settingValues, "TooFewSeeders", ref _TooFewSeeders);
                TryUpdateSetting(settingValues, "TooOldDays", ref _TooOldDays);
                TryUpdateSetting(settingValues, "TooNewMinutes", ref _TooNewMinutes);
                TryUpdateSetting(settingValues, "MinimumDownloadQuality", ref _MinimumDownloadQuality);
                TryUpdateSetting(settingValues, "QualityOverrideHours", ref _QualityOverrideHours);
                TryUpdateSetting(settingValues, "SeedingTimeHours", ref _SeedingTimeHours);
                TryUpdateSetting(settingValues, "WebserverPort", ref _WebserverPort);
                TryUpdateSetting(settingValues, "SeedingRatio", ref _SeedingRatio);
                TryUpdateSetting(settingValues, "UseRatio", ref _UseRatio);
                TryUpdateSetting(settingValues, "ExcludeBatchReleases", ref _ExcludeBatchReleases);
                TryUpdateSetting(settingValues, "EnableWebServer", ref _EnableWebServer);
                TryUpdateSetting(settingValues, "ListeningIP", ref _ListeningIP);
                TryUpdateSetting(settingValues, "DefaultPath", ref _DefaultPath);
                TryUpdateSetting(settingValues, "SearchPaths", ref _SearchPaths);
                TryUpdateSetting(settingValues, "NeedsConvertFileName", ref _NeedsConvertFileName);
                TryUpdateSetting(settingValues, "VerifiedH264MarkerSuffix", ref _VerifiedH264MarkerSuffix);
                TryUpdateSetting(settingValues, "EnableExistingVideoScanAndOptimize", ref _EnableExistingVideoScanAndOptimize);
                TryUpdateSetting(settingValues, "EnableMissingEpisodeSearch", ref _EnableMissingEpisodeSearch);
                TryUpdateSetting(settingValues, "EnableCorruptedFileQuarantineAndRedownload", ref _EnableCorruptedFileQuarantineAndRedownload);
                TryUpdateSetting(settingValues, "EnableMissingAndCorruptedScanOnSearchPaths", ref _EnableMissingAndCorruptedScanOnSearchPaths);
                TryUpdateSetting(settingValues, "ExtractSubtitlesAfterEncode", ref _ExtractSubtitlesAfterEncode);
                TryUpdateSetting(settingValues, "PreferredVideoCodec", ref _PreferredVideoCodec);
                TryUpdateSetting(settingValues, "PreferredContainer", ref _PreferredContainer);
                TryUpdateSetting(settingValues, "WorkerClaimFileName", ref _WorkerClaimFileName);
                TryUpdateSetting(settingValues, "WorkerClaimStaleSeconds", ref _WorkerClaimStaleSeconds);
                TryUpdateSetting(settingValues, "WorkerId", ref _WorkerId);
                TryUpdateSetting(settingValues, "WorkerScanIntervalMs", ref _WorkerScanIntervalMs);
                TryUpdateSetting(settingValues, "WorkerClaimRefreshMs", ref _WorkerClaimRefreshMs);
                TryUpdateSetting(settingValues, "UncensoredEpisodeRegex", ref _UncensoredEpisodeRegex);
                TryUpdateSetting(settingValues, "CustomLanguageNameRegex", ref _CustomLanguageNameRegex);
                TryUpdateSetting(settingValues, "CustomLanguageDescriptionRegex", ref _CustomLanguageDescriptionRegex);
                TryUpdateSetting(settingValues, "UseCustomLanguage", ref _UseCustomLanguage);
                TryUpdateSetting(settingValues, "SecondaryLanguageNameRegex", ref _SecondaryLanguageNameRegex);
                TryUpdateSetting(settingValues, "SecondaryLanguageDescriptionRegex", ref _SecondaryLanguageDescriptionRegex);
                TryUpdateSetting(settingValues, "UseSecondaryLanguageWhenNoPreferred", ref _UseSecondaryLanguageWhenNoPreferred);
                TryUpdateSetting(settingValues, "SecondaryLanguageDelayDays", ref _SecondaryLanguageDelayDays);
                TryUpdateSetting(settingValues, "OutputTranscodeCommandLineArguments", ref _OutputTranscodeCommandLineArguments);
                TryUpdateSetting(settingValues, "UseTranscodingHWAccel", ref _UseTranscodingHWAccel);
                TryUpdateSetting(settingValues, "UserName", ref _UserName);
                TryUpdateSetting(settingValues, "Password", ref _Password);

                NormalizeQualitySettings(settingValues);

                if (InvalidSettings)
                {
                    InvalidSettings = false;
                    List<string> newSettings = [];
                    foreach(KeyValuePair<string,string> setting in settingValues)
                    {
                        newSettings.Add($"{setting.Key} = {setting.Value}");
                    }
                    File.WriteAllLines(Global.SettingsPath, newSettings);
                }

            }
            catch (Exception ex)
            {
                Global.TaskAdmin.Logger.EX_Log($"Failed to load settings file: {ex.Message}", "LoadSettings");
            }            
        }

        /// <summary>
        /// Ensures MinimumDownloadQuality is one of the supported tiers. An unrecognized value
        /// is replaced with the default and the settings file is marked for rewrite.
        /// </summary>
        private void NormalizeQualitySettings(Dictionary<string, string> settingValues)
        {
            string normalized = NormalizeMinimumDownloadQuality(_MinimumDownloadQuality);
            if (!string.Equals(normalized, _MinimumDownloadQuality, StringComparison.Ordinal))
            {
                Global.TaskAdmin.Logger.EX_Log(
                    $"MinimumDownloadQuality '{_MinimumDownloadQuality}' is not a supported tier. Using '{normalized}'.",
                    "LoadAndValidateSettingsFile");
                _MinimumDownloadQuality = normalized;
                settingValues["MinimumDownloadQuality"] = normalized;
                InvalidSettings = true;
            }
        }

        /// <summary>
        /// Returns the canonical quality tier for a user-supplied value, or the default when unrecognized.
        /// </summary>
        public static string NormalizeMinimumDownloadQuality(string value)
        {
            if (string.IsNullOrWhiteSpace(value)) return "1080p";
            string trimmed = value.Trim();
            if (string.Equals(trimmed, "<480p", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(trimmed, "lt480p", StringComparison.OrdinalIgnoreCase)) return "<480p";
            if (string.Equals(trimmed, "480p", StringComparison.OrdinalIgnoreCase)) return "480p";
            if (string.Equals(trimmed, "720p", StringComparison.OrdinalIgnoreCase)) return "720p";
            if (string.Equals(trimmed, "1080p", StringComparison.OrdinalIgnoreCase)) return "1080p";
            if (string.Equals(trimmed, "2k", StringComparison.OrdinalIgnoreCase)) return "2K";
            if (string.Equals(trimmed, "4k", StringComparison.OrdinalIgnoreCase)) return "4K";
            return "1080p";
        }

        private void TryUpdateSetting<T>(Dictionary<string, string> settingValues, string key, ref T variable)
        {
            if (settingValues.TryGetValue(key, out string? value))
            {
                try
                {
                    if (typeof(T) == typeof(string[]))
                    {
                        // Parse as semicolon-separated (safer for paths with commas); replace embedded ';' to prevent mis-splits.
                        string[] arrayValue = [.. value.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                                              .Select(p =>
                                              {
                                                  if (p.Contains(';'))
                                                  {
                                                      Global.TaskAdmin.Logger.Log($"Warning: Path for '{key}' '{p}' contains semicolon - replacing with '_'.", "LoadSettings");
                                                      return p.Replace(";", "_");
                                                  }
                                                  return p;
                                              })
                                              .Where(p => !string.IsNullOrWhiteSpace(p))];

                        // Log if empty after filtering
                        if (arrayValue.Length == 0)
                        {
                            Global.TaskAdmin.Logger.Log($"Warning: All paths for '{key}' were empty or invalid after filtering.", "LoadSettings");
                        }

                        foreach (var path in arrayValue)
                        {
                            if (!Directory.Exists(path))
                            {
                                Global.TaskAdmin.Logger.Log($"Warning: Search path for '{key}' '{path}' does not exist. Entry will be added but consider creating the directory or removing the entry.", "LoadSettings");
                            }
                        }
                        variable = (T)(object)arrayValue;
                    }
                    else
                    {
                        variable = (T)Convert.ChangeType(value, typeof(T));
                    }
                }
                catch (Exception ex)
                {
                    Global.TaskAdmin.Logger.EX_Log($"Failed to parse {key}: {ex.Message}. Using default.", "LoadSettings");
                    if (typeof(T) == typeof(string[]))
                    {
                        if (variable != null)
                        {
                            settingValues[key] = string.Join(";", (string[])(object)variable);
                        }
                        else
                        {
                            Global.TaskAdmin.Logger.EX_Log($"Failed to use default in {key}. Setting will be set to empty.", "LoadSettings");
                            Global.TaskAdmin.Logger.EX_Log($"This should not be null. If this is a fork, nag the Authors.", "LoadSettings");
                            settingValues[key] = string.Empty; // For safety, but should not happen because defaults are not null.
                        }
                    }
                    else
                    {
                        settingValues[key] = (variable?.ToString()) ?? string.Empty;
                    }
                    InvalidSettings = true;
                }
            }
            else
            {
                if (typeof(T) == typeof(string[]))
                {
                    if (variable != null)
                    {
                        settingValues.Add(key, string.Join(";", (string[])(object)variable));
                    }
                    else
                    {
                        Global.TaskAdmin.Logger.EX_Log($"Failed to set value in {key}. Setting will be set to empty.", "LoadSettings");
                        settingValues.Add(key, string.Empty); // For safety, but again, should not happen because defaults are not null.
                    }
                }
                else
                {
                    settingValues.Add(key, (variable?.ToString()) ?? string.Empty);
                }
                InvalidSettings = true;
            }
        }

        public bool HasFileBeenModified(string filePath)
        {
            if (!File.Exists(filePath))
            {
                Global.TaskAdmin.Logger.EX_Log($"Failed to load settings file: File does not Exist!", "LoadSettings");
                return false;
            }

            DateTime currentWriteTime = File.GetLastWriteTime(filePath);
            if (LastWriteTimes.TryGetValue(filePath, out DateTime lastCheckWriteTime))
            {
                bool hasBeenModified = currentWriteTime > lastCheckWriteTime;

                if (hasBeenModified)
                {
                    LastWriteTimes[filePath] = currentWriteTime;
                    return true;
                }
                return false;
            }
            else
            {
                LastWriteTimes.Add(filePath, currentWriteTime);
                return false;
            }
        }


    }
}
