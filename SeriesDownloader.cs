using System.Net;
using MonoTorrent;
using MonoTorrent.Client;
using System.Data;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using static AniDownloaderTerminal.SeriesDownloader.EpisodeToDownload;

namespace AniDownloaderTerminal
{
    public partial class SeriesDownloader
    {
        public Dictionary<string, EpisodeToDownload> Episodes = [];
        private readonly ClientEngine engine;
        private static readonly string[] sourceArray = [".mp4", ".mkv"];

        /// <summary>
        /// Line in the verification marker that records a passed completeness check.
        /// </summary>
        private const string CompleteEncodeMarkerLine = "complete=true";

        /// <summary>
        /// Seconds between claim heartbeats while ffmpeg or mkvmerge runs. Same cadence as EncoderWorker.
        /// </summary>
        private const int ClaimHeartbeatIntervalSeconds = 2;

        [GeneratedRegex("frame=\\s*(\\d+)")]
        private static partial Regex FFmpegFrameRegex();
        [GeneratedRegex(@"(Duration: )([0-9]{2}:[0-9]{2}:[0-9]{2}\.[0-9]{2})")]
        private static partial Regex FFmpegDurationRegex();
        [GeneratedRegex(@"time=(\d{2}:\d{2}:\d{2}\.\d{2}).+?speed=(\d{1,20}\.*\d{1,20})x")]
        private static partial Regex FFmpegTimeSpeedRegex();
        // Trailing 1-3 digits on a temp folder name, matching Program.TempFolderEpisodeNumberRegex.
        [GeneratedRegex(@"\d{1,3}$")]
        private static partial Regex TempFolderEpisodeNumberRegex();

        public SeriesDownloader()
        {
            Random rand = new();
            int randPort = rand.Next(50200, 55000);
            EngineSettingsBuilder settingBuilder = new()
            {
                AllowPortForwarding = true,
                AutoSaveLoadDhtCache = true,
                AutoSaveLoadFastResume = true,
                AutoSaveLoadMagnetLinkMetadata = true,
                ListenEndPoints = new Dictionary<string, IPEndPoint>
                {
                    { "ipv4", new IPEndPoint(IPAddress.Any, 58123) },
                    { "ipv6", new IPEndPoint(IPAddress.IPv6Any, 58123) }
                },
                DhtEndPoint = new IPEndPoint(IPAddress.Any, randPort),
                MaximumUploadRate = 13107200,
                MaximumOpenFiles = 30,
                MaximumConnections = 400,
                AllowHaveSuppression = true,
                MaximumHalfOpenConnections = 15,
            };
            engine = new ClientEngine(settingBuilder.ToSettings());
        }

        /// <summary>
        /// Stops every loaded torrent so MonoTorrent flushes fast-resume data before the process exits.
        /// </summary>
        public async Task StopAllTorrentsAsync()
        {
            try
            {
                await engine.StopAllAsync();
            }
            catch (Exception ex)
            {
                Global.TaskAdmin.Logger.EX_Log(ex.Message, "StopAllTorrentsAsync");
            }
        }

        /// <summary>
        /// Re-attaches torrents left in a temporary folder by a previous run so download or seeding can continue.
        /// </summary>
        /// <remarks>
        /// How it works: only folders that still contain a .torrent file and a Downloading,
        /// DownloadedSeeding, or EncodedSeeding state file are considered. The torrent is added
        /// from the local file (no re-download) and started. Incomplete torrents stay Downloading.
        /// A live Seeding state restores DownloadedSeeding, or EncodedSeeding when the episode
        /// was already encoded, so CleanEncodedFiles can keep seeding until the configured ratio.
        /// A previous state file is never treated as proof of completion by itself.
        /// </remarks>
        public async Task ResumeExistingTorrentsAsync()
        {
            List<string> seriesPaths = [];
            lock (Global.SeriesTable)
            {
                foreach (DataRow row in Global.SeriesTable.Rows)
                {
                    string? seriesPath = row["Path"]?.ToString();
                    if (string.IsNullOrWhiteSpace(seriesPath)) continue;
                    if (!Directory.Exists(seriesPath)) continue;
                    seriesPaths.Add(seriesPath);
                }
            }

            foreach (string seriesPath in seriesPaths)
            {
                string[] tempDirs;
                try
                {
                    tempDirs = Directory.GetDirectories(seriesPath, "*.temp");
                }
                catch (Exception ex)
                {
                    Global.TaskAdmin.Logger.EX_Log($"Failed to list temp folders in '{seriesPath}': {ex.Message}", "ResumeExistingTorrentsAsync");
                    continue;
                }

                foreach (string tempDirPath in tempDirs)
                {
                    await ResumeOneTempFolderAsync(seriesPath, tempDirPath);
                }
            }
        }

        /// <summary>
        /// Resumes a single temporary episode folder when it still has a torrent or magnet file and a download, seed, or encoded-seed state.
        /// </summary>
        /// <remarks>
        /// How it works: looks for {name}.torrent or {name}.magnet. A magnet file contains a single magnet URI.
        /// The torrent is added from the local file or magnet (no re-download of the .torrent) and started.
        /// Called on startup and from the periodic scan so a manually dropped folder is picked up while the process is running.
        /// </remarks>
        public async Task ResumeOneTempFolderAsync(string seriesPath, string tempDirPath)
        {
            string episodeName = Path.GetFileNameWithoutExtension(tempDirPath).Trim();
            if (string.IsNullOrWhiteSpace(episodeName)) return;

            Match numberMatch = TempFolderEpisodeNumberRegex().Match(episodeName);
            if (!numberMatch.Success) return;
            if (!int.TryParse(numberMatch.Value, out int episodeNumber)) return;

            lock (Episodes)
            {
                if (Episodes.ContainsKey(episodeName)) return;
            }

            string torrentFilePath = Path.Combine(tempDirPath, episodeName + ".torrent");
            string magnetFilePath = Path.Combine(tempDirPath, episodeName + ".magnet");
            bool hasTorrent = File.Exists(torrentFilePath);
            bool hasMagnet = File.Exists(magnetFilePath);
            if (!hasTorrent && !hasMagnet) return;

            bool wasDownloading = File.Exists(Path.Combine(tempDirPath, "state.Downloading"));
            bool wasSeeding = File.Exists(Path.Combine(tempDirPath, "state.DownloadedSeeding"));
            bool wasEncodedSeeding = File.Exists(Path.Combine(tempDirPath, "state.EncodedSeeding"));
            if (!wasDownloading && !wasSeeding && !wasEncodedSeeding) return;

            // Local path or magnet keeps TorrentName non-empty so ratio/time cleanup still applies.
            string sourceIdentifier = hasTorrent ? torrentFilePath : magnetFilePath;
            EpisodeToDownload episode = new(sourceIdentifier, episodeName, seriesPath, episodeNumber);
            episode.ResumeAsEncodedSeeding = wasEncodedSeeding;
            lock (Episodes)
            {
                if (Episodes.ContainsKey(episodeName)) return;
                Episodes.Add(episodeName, episode);
            }

            try
            {
                TorrentManager? manager = null;
                if (hasTorrent)
                {
                    manager = GetEngineTorrentManagerByPath(torrentFilePath, tempDirPath);
                    manager ??= await engine.AddAsync(torrentFilePath, tempDirPath);
                }
                else
                {
                    string magnetUri = File.ReadAllText(magnetFilePath).Trim();
                    if (string.IsNullOrWhiteSpace(magnetUri)) return;
                    // Add via MagnetLink so MonoTorrent uses the infohash for metadata files.
                    // Passing the raw magnet string makes it treat the entire URI as a path component,
                    // which exceeds filesystem path limits.
                    MagnetLink magnet = MagnetLink.Parse(magnetUri);
                    manager = await engine.AddAsync(magnet, tempDirPath);
                }
                if (manager == null) return;
                AttachTorrentEventHandlers(episode, manager);
                await manager.StartAsync();

                lock (episode)
                {
                    episode.TorrentManager = manager;
                    // Never promote from the old state file alone. Only a live Seeding state is complete.
                    // EncodedSeeding is restored only when the torrent is actually seeding, so the
                    // ratio/time rules in CleanEncodedFiles keep running instead of re-encoding.
                    if (manager.State == TorrentState.Seeding)
                    {
                        if (wasEncodedSeeding)
                        {
                            episode.SetState(State.EncodedSeeding);
                            episode.StatusDescription = "Encoded-Seeding";
                        }
                        else
                        {
                            episode.SetState(State.DownloadedSeeding);
                            episode.StatusDescription = "Downloaded-Seeding";
                        }
                        episode.StatusPercentage = 100;
                    }
                    else
                    {
                        episode.SetState(State.Downloading);
                        episode.StatusDescription = "Downloading";
                        episode.StatusPercentage = Convert.ToInt32(manager.Progress);
                    }
                }

                Global.TaskAdmin.Logger.Log($"Resumed torrent for '{episodeName}' from '{torrentFilePath}'.", "ResumeExistingTorrentsAsync");
            }
            catch (Exception ex)
            {
                Global.TaskAdmin.Logger.EX_Log($"Failed to resume '{episodeName}': {ex.Message}", "ResumeExistingTorrentsAsync");
                lock (episode)
                {
                    episode.StatusDescription = "Resume failed";
                }
            }
        }

        /// <summary>
        /// Attaches the torrent event handlers used for status and state transitions.
        /// </summary>
        private static void AttachTorrentEventHandlers(EpisodeToDownload episode, TorrentManager manager)
        {
            manager.TorrentStateChanged += (o, e) => TorrentStateChangedDelegate(e, episode);
            manager.PeerConnected += (o, e) => TorrentConnectionSuccessfulDelegate(e, episode);
            manager.ConnectionAttemptFailed += (o, e) => TorrentConnectionAttemptFailedDelegate(e, episode);
            manager.PieceHashed += (o, e) => TorrentPieceHashedDelegate(e, episode);
        }


        /// <summary>
        /// Class holding episode to download data.
        /// </summary>
        /// <param name="URL">Url of the torrent file.</param>
        /// <param name="epName">Name of the episode without extension</param>
        /// <param name="episodePath">episodePath is only the folder, not the complete file path, this class calculates the file path in the method getEpisodeFilePathWitoutExtension()</param>
        /// <param name="number">Number of the episode, unused but exposed</param>
        public class EpisodeToDownload(string URL, string epName, string episodePath, int number)
        {
            public string TorrentURL { get; } = URL;
            public string TorrentName { get; } = Path.GetFileNameWithoutExtension(URL);
            public string Name { get; } = epName;
            /// <summary>
            /// Folder where the episode will be stored.
            /// </summary>
            public string DownloadPath { get; } = episodePath;
            public TorrentManager? TorrentManager { get; set; }
            public int Number { get; } = number;
            public Double StatusPercentage { get; set; }
            public string StatusDescription { get; set; } = "Queued for Download";
            /// <summary>
            /// True when this episode was chosen from the secondary language because no preferred-language
            /// release was available. A sidecar marker (finalfile.nonpreferred) is written when the
            /// video file is finalized.
            /// </summary>
            public bool IsNonPreferredLanguage { get; set; }
            /// <summary>
            /// Set when a previous run had already encoded this episode. A later Seeding
            /// transition must restore EncodedSeeding instead of DownloadedSeeding.
            /// </summary>
            public bool ResumeAsEncodedSeeding { get; set; }

            private DateTime _stateTime = DateTime.Now;
            public State GetState { get => _episodeState; }
            private State _episodeState = State.NotStarted;

            public DateTime StateTime { get { return _stateTime; } }
            public State EpisodeState { get { return _episodeState; } }

            public void SetState(State state)
            {
                _stateTime = DateTime.Now;
                _episodeState = state;

                foreach (string file in Directory.EnumerateFiles(GetTempDownloadPath()))
                {
                    string filename = Path.GetFileName(file);
                    if (filename.StartsWith("state."))
                    {
                        File.Delete(file);
                    }
                }
                string filepath = GetTempDownloadPath() + "/state." + state.ToString();
                File.WriteAllText(filepath, state.ToString());
            }

            public string GetTempDownloadPath()
            {
                return Path.Combine(DownloadPath, Name + ".temp");
            }

            public string GetTorrentFilePath()
            {
                return GetTempDownloadPath() + "/" + Name + ".torrent";
            }

            public string GetEpisodeFilePathWitoutExtension()
            {
                return DownloadPath + "/" + Name;
            }

            public double GetTorrentRatio()
            {
                if (TorrentManager == null) return 0;

                long uploaded = TorrentManager.Monitor.DataBytesSent;
                long downloaded = TorrentManager.Monitor.DataBytesReceived;
                if (downloaded > 0)
                    return (double)uploaded / downloaded;

                // Fast resume restores which pieces are complete, not the download counter.
                // Use the torrent size so a resumed seed shows a real ratio instead of NaN.
                long size = TorrentManager.Torrent?.Size ?? 0;
                if (size <= 0) return 0;
                return (double)uploaded / size;
            }


            public enum State
            {
                NotStarted,
                Downloading,
                DownloadedSeeding,
                ReEncoding,
                EncodedSeeding,
                EncodedFound,
                DownloadedFound = DownloadedSeeding
            }

        }


        public void AddTorrentToDictionary(string downloadurl, string downloadPath, string episodeName, int episodeNumber)
        {
            EpisodeToDownload episode = new(downloadurl, episodeName, downloadPath, episodeNumber);
            lock (Episodes)
            {
                foreach (EpisodeToDownload ep in Episodes.Values)
                {
                    if (ep.TorrentURL.Equals(episode.TorrentURL))
                    {
                        Global.TaskAdmin.Logger.Log("Duplicate torrent URL detected for '" + episode.Name + "' Skipping...", "AddTorrentToDictionary");
                        return;
                    }

                }
                Episodes.Add(episode.Name, episode);
            }
        }

        public void AddFoundEpisodeToDictionary(EpisodeToDownload episode)
        {
            lock (Episodes)
            {
                Episodes.Add(episode.Name, episode);
            }
        }

        public void StartDownloads()
        {
            try
            {
                foreach (KeyValuePair<string, EpisodeToDownload> pair in Episodes)
                {
                    if (!pair.Value.EpisodeState.Equals(EpisodeToDownload.State.NotStarted)) continue;
                    EpisodeToDownload episode = pair.Value;

                    string tempDownloadDirPath = episode.GetTempDownloadPath();
                    string torrentFilePath = episode.GetTorrentFilePath();

                    if (!Directory.Exists(tempDownloadDirPath)) Directory.CreateDirectory(tempDownloadDirPath);
                    if (File.Exists(torrentFilePath)) File.Delete(torrentFilePath);

                    if (!Global.DownloadFileToPath(episode.TorrentURL, torrentFilePath)) continue;
                    Torrent torrent = Torrent.Load(torrentFilePath);

                    TorrentManager? manager = GetEngineTorrentManagerByPath(torrentFilePath, tempDownloadDirPath);
                    manager ??= Task.Run(() => engine.AddAsync(torrentFilePath, tempDownloadDirPath)).Result;

                    lock (episode)
                    {
                        episode.TorrentManager = manager;
                        AttachTorrentEventHandlers(episode, episode.TorrentManager);
                        _ = Task.Run(() =>
                        {
                            episode.TorrentManager.StartAsync();

                        });
                        episode.SetState(EpisodeToDownload.State.Downloading);
                        episode.StatusDescription = "Downloading";
                    }
                }
            }
            catch (Exception ex)
            {
                Global.TaskAdmin.Logger.EX_Log(ex.Message, "StartDownloads");
            }
        }

        public TorrentManager? GetEngineTorrentManagerByPath(string metadataPath, string saveDirectory)
        {
            foreach (TorrentManager torrentManager in engine.Torrents)
            {
                string dir = torrentManager.SavePath;
                string met = torrentManager.MetadataPath;
                if (metadataPath.Equals(met) && saveDirectory.Equals(dir)) return torrentManager;
            }
            return null;

        }

        public void StartConversions()
        {
            try
            {
                // Collect candidates first so we can prioritize real downloads (with TorrentURL)
                // over "found" episodes (empty TorrentURL / DownloadedFound). This places
                // newly downloaded torrents at the front of the conversion "queue".
                // Also re-queue ReEncoding episodes whose claim is gone/stale (crash, killed
                // ffmpeg, missing tools, etc.) so they are not stuck forever.
                List<EpisodeToDownload> candidates = [];
                foreach (var pair in Episodes)
                {
                    var ep = pair.Value;
                    if (ep.EpisodeState == EpisodeToDownload.State.DownloadedSeeding)
                    {
                        candidates.Add(ep);
                    }
                    else if (ep.EpisodeState == EpisodeToDownload.State.ReEncoding)
                    {
                        string tp = ep.GetTempDownloadPath();
                        if (!EncodingClaim.IsActivelyClaimed(tp))
                            candidates.Add(ep);
                    }
                }

                // Prioritize: episodes that came from a torrent download (have TorrentURL) first,
                // then series that were discovered on disk (found / needs-convert / non-h264).
                candidates = [.. candidates.OrderBy(e => string.IsNullOrWhiteSpace(e.TorrentURL) ? 1 : 0)];

                foreach (var episode in candidates)
                {
                    // Re-check state in case another thread changed it while we were collecting
                    if (episode.EpisodeState != EpisodeToDownload.State.DownloadedSeeding &&
                        episode.EpisodeState != EpisodeToDownload.State.ReEncoding)
                        continue;

                    string tempPath = episode.GetTempDownloadPath();

                    // Worker already finished this episode on disk → adopt the result and
                    // let CleanEncodedFiles remove the temp folder (no re-encode, no 0% stall).
                    if (TryAdoptWorkerCompletedEncode(episode, tempPath))
                        continue;

                    // Skip if a remote worker already holds a fresh claim on this episode.
                    if (EncodingClaim.IsActivelyClaimed(tempPath, byOtherThanWorkerId: EncodingClaim.GetLocalWorkerId()))
                    {
                        var remote = EncodingClaim.TryRead(tempPath);
                        lock (episode)
                        {
                            episode.StatusDescription = remote != null
                                ? $"Remote: {remote.WorkerId} ({remote.Progress:0}%)"
                                : "Remote encoding";
                            episode.StatusPercentage = remote?.Progress ?? episode.StatusPercentage;
                        }
                        continue;
                    }

                    string? sourceFile = FindSourceFile(episode, tempPath);
                    if (sourceFile == null) continue;

                    if (!ConvertFile(episode, sourceFile))
                    {
                        Global.TaskAdmin.Logger.EX_Log($"ConvertFile returned False for: {episode.Name}. File: {sourceFile}", "StartConversions");
                        continue;
                    }

                    lock (episode)
                    {
                        episode.SetState(EpisodeToDownload.State.EncodedSeeding);
                        episode.StatusPercentage = 100;
                        episode.StatusDescription = "Encoded-Seeding";
                    }
                }
            }
            catch (Exception ex)
            {
                Global.TaskAdmin.Logger.EX_Log(ex.Message, "StartConversions");
            }
        }

        /// <summary>
        /// Promotes an episode whose final file is already a complete encode (finished by a remote worker
        /// or a previous run) so it shows 100% and is eligible for CleanEncodedFiles instead of sitting
        /// at 0% as DownloadedSeeding forever.
        /// </summary>
        /// <remarks>
        /// How it works: a state.Encoded* file or a codec probe alone is not trusted, because an interrupted
        /// encode leaves both behind. The final file must pass EncodeVerification.IsFinalEncodeComplete
        /// against the source. A stale claim from an encoder that is gone is released. When the folder
        /// says encoded but the final file is missing or incomplete, the episode stays DownloadedSeeding
        /// and its state file is rewritten so it is encoded again.
        /// </remarks>
        private static bool TryAdoptWorkerCompletedEncode(EpisodeToDownload episode, string tempPath)
        {
            try
            {
                bool diskEncoded = EncodingClaim.HasFinishedEncodeState(tempPath);

                if (EncodingClaim.IsAbandonedEncode(tempPath))
                {
                    Global.TaskAdmin.Logger.Log($"Releasing the claim of an interrupted encode for '{episode.Name}'.", "TryAdoptWorkerCompletedEncode");
                    EncodingClaim.ReleaseAbandoned(tempPath);
                }

                string? sourceFile = FindSourceFile(episode, tempPath);
                if (!HasCompleteFinalEncode(episode, sourceFile))
                {
                    if (diskEncoded)
                        ResetIncompleteEncode(episode, "the state file says encoded but the final file is missing or incomplete");
                    return false;
                }

                lock (episode)
                {
                    // No torrent on this process → EncodedFound (cleanup immediately).
                    // Otherwise EncodedSeeding so ratio/time rules still apply.
                    // A locally resumed torrent is not a remote worker.
                    if (episode.TorrentManager == null || string.IsNullOrWhiteSpace(episode.TorrentURL))
                    {
                        episode.SetState(State.EncodedFound);
                        episode.StatusDescription = "Encoded-Found (worker)";
                    }
                    else
                    {
                        episode.SetState(State.EncodedSeeding);
                        episode.StatusDescription = episode.ResumeAsEncodedSeeding
                            ? "Encoded-Seeding"
                            : "Encoded-Seeding (worker)";
                    }
                    episode.StatusPercentage = 100;
                }
                WriteNonPreferredLanguageMarker(episode);
                return true;
            }
            catch (Exception ex)
            {
                Global.TaskAdmin.Logger.Debug_Log(
                    $"TryAdoptWorkerCompletedEncode failed for '{episode.Name}': {ex.Message}",
                    "StartConversions");
                return false;
            }
        }

        /// <summary>
        /// Finds the source video for an episode inside its .temp folder. Returns null when no video is left.
        /// </summary>
        /// <remarks>
        /// How it works: prefers files whose name contains the episode number as a whole word, then the
        /// file whose trailing number is closest to the episode number.
        /// </remarks>
        private static string? FindSourceFile(EpisodeToDownload episode, string tempPath)
        {
            if (!Directory.Exists(tempPath))
                return null;

            int episodeNumber = episode.Number;

            // Regex with word boundary for better accuracy
            Regex episodeNumberRegex = new($@"\b{episodeNumber}\d{{0,2}}\b", RegexOptions.Compiled);

            // Fetch all candidate files
            List<string> candidateFiles = Directory
                .GetFiles(tempPath, "*", SearchOption.AllDirectories)
                .Where(file => sourceArray.Contains(Path.GetExtension(file)?.ToLowerInvariant()))
                .ToList();

            // Sort based on regex match and closest number
            List<string> sortedFiles = candidateFiles
                .OrderByDescending(file => episodeNumberRegex.IsMatch(Path.GetFileNameWithoutExtension(file)))
                .ThenBy(file => Math.Abs(GetLastNumber(Path.GetFileNameWithoutExtension(file)) - episodeNumber))
                .ToList();

            if (sortedFiles.Count == 0)
                return null;

            return sortedFiles[0];
        }

        /// <summary>
        /// True when the episode's final file exists with one of the output extensions and is a complete
        /// encode of <paramref name="sourceFile"/>.
        /// </summary>
        private static bool HasCompleteFinalEncode(EpisodeToDownload episode, string? sourceFile)
        {
            foreach (string extension in sourceArray)
            {
                string finalPath = episode.GetEpisodeFilePathWitoutExtension() + extension;
                if (EncodeVerification.IsFinalEncodeComplete(finalPath, sourceFile))
                    return true;
            }

            return false;
        }

        /// <summary>
        /// True when CleanEncodedFiles may delete the episode's .temp folder: the folder is gone, holds no
        /// source video, or the final file is a complete encode of that source.
        /// </summary>
        private static bool IsSourceSafeToClean(EpisodeToDownload episode)
        {
            string tempPath = episode.GetTempDownloadPath();
            if (!Directory.Exists(tempPath))
                return true;

            string? sourceFile = FindSourceFile(episode, tempPath);
            if (sourceFile == null)
                return true;

            return HasCompleteFinalEncode(episode, sourceFile);
        }

        /// <summary>
        /// Moves an episode whose encode did not finish back to DownloadedSeeding so StartConversions
        /// encodes it again. The source inside the .temp folder is kept.
        /// </summary>
        private static void ResetIncompleteEncode(EpisodeToDownload episode, string reason)
        {
            Global.TaskAdmin.Logger.Log($"Re-queueing '{episode.Name}' for encoding: {reason}.", "ResetIncompleteEncode");
            lock (episode)
            {
                // Otherwise a resumed torrent would flip the episode back to EncodedSeeding.
                episode.ResumeAsEncodedSeeding = false;
                episode.SetState(State.DownloadedSeeding);
                episode.StatusDescription = "Downloaded-Seeding (encode incomplete)";
                episode.StatusPercentage = 100;
            }
        }

        private static int GetLastNumber(string fileName)
        {
            var parts = fileName.Split([' ', '-', '_'], StringSplitOptions.RemoveEmptyEntries);
            return parts.Reverse().FirstOrDefault(part => int.TryParse(part, out _)) is string numStr && int.TryParse(numStr, out int num) ? num : int.MaxValue;
        }

        /// <summary>
        /// Probes a video file with ffprobe to determine if the primary video stream uses the
        /// preferred codec from Settings.PreferredVideoCodec ("h264" or "hevc").
        /// Returns true only when the codec matches; any error, missing stream or other codec
        /// is treated as "needs conversion".
        /// </summary>
        public static bool IsPreferredCodecVideo(string filePath)
        {
            if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
                return false;

            try
            {
                using Process p = new();
                p.StartInfo.FileName = "ffprobe";
                p.StartInfo.Arguments = $"-v error -select_streams v:0 -show_entries stream=codec_name -of default=noprint_wrappers=1:nokey=1 \"{filePath}\"";
                p.StartInfo.RedirectStandardOutput = true;
                p.StartInfo.RedirectStandardError = true;
                p.StartInfo.UseShellExecute = false;
                p.StartInfo.CreateNoWindow = true;
                p.Start();
                string output = p.StandardOutput.ReadToEnd().Trim();
                // Drain stderr to avoid deadlocks on some platforms
                _ = p.StandardError.ReadToEnd();
                p.WaitForExit(15000);

                if (p.ExitCode != 0 || string.IsNullOrWhiteSpace(output))
                    return false;

                string preferred = NormalizePreferredCodec(Settings.PreferredVideoCodec);
                return output.Equals(preferred, StringComparison.OrdinalIgnoreCase);
            }
            catch (Exception ex)
            {
                Global.TaskAdmin.Logger.Debug_Log($"IsPreferredCodecVideo probe failed for '{filePath}': {ex.Message}", "IsPreferredCodecVideo");
                return false;
            }
        }

        /// <summary>
        /// When Settings.ExtractSubtitlesAfterEncode is true, probes the encoded file for subtitle
        /// streams and extracts each one to an individual external file next to the video.
        /// Files are named {basename}.{language}.{extension} (language falls back to "und").
        /// Duplicate languages receive a numeric suffix. Extraction failures are logged but do not
        /// throw and do not affect the encoded video.
        /// </summary>
        public static void ExtractExternalSubtitles(string videoPath)
        {
            if (!Settings.ExtractSubtitlesAfterEncode)
                return;
            if (string.IsNullOrWhiteSpace(videoPath) || !File.Exists(videoPath))
                return;

            try
            {
                using Process probe = new();
                probe.StartInfo.FileName = "ffprobe";
                probe.StartInfo.Arguments = $"-v quiet -print_format json -show_streams -select_streams s \"{videoPath}\"";
                probe.StartInfo.RedirectStandardOutput = true;
                probe.StartInfo.RedirectStandardError = true;
                probe.StartInfo.UseShellExecute = false;
                probe.StartInfo.CreateNoWindow = true;
                probe.Start();
                string json = probe.StandardOutput.ReadToEnd();
                _ = probe.StandardError.ReadToEnd();
                probe.WaitForExit(15000);

                if (probe.ExitCode != 0 || string.IsNullOrWhiteSpace(json))
                    return;

                using JsonDocument doc = JsonDocument.Parse(json);
                if (!doc.RootElement.TryGetProperty("streams", out JsonElement streams) || streams.ValueKind != JsonValueKind.Array)
                    return;

                string directory = Path.GetDirectoryName(videoPath) ?? string.Empty;
                string baseName = Path.GetFileNameWithoutExtension(videoPath);
                Dictionary<string, int> languageCounts = new();

                int streamIndex = 0;
                foreach (JsonElement stream in streams.EnumerateArray())
                {
                    string codec = "sub";
                    if (stream.TryGetProperty("codec_name", out JsonElement codecEl) && codecEl.ValueKind == JsonValueKind.String)
                        codec = codecEl.GetString() ?? "sub";

                    string language = "und";
                    if (stream.TryGetProperty("tags", out JsonElement tags) && tags.ValueKind == JsonValueKind.Object)
                    {
                        if (tags.TryGetProperty("language", out JsonElement langEl) && langEl.ValueKind == JsonValueKind.String)
                            language = langEl.GetString() ?? "und";
                    }
                    language = SanitizeLanguageCode(language);

                    string extension = MapSubtitleCodecToExtension(codec);
                    if (string.IsNullOrEmpty(extension))
                    {
                        streamIndex++;
                        continue;
                    }

                    string langKey = language;
                    if (!languageCounts.ContainsKey(langKey))
                        languageCounts[langKey] = 0;
                    int count = languageCounts[langKey]++;
                    string suffix = count == 0 ? language : $"{language}.{count}";

                    string outputName = $"{baseName}.{suffix}.{extension}";
                    string outputPath = Path.Combine(directory, outputName);

                    ExtractSingleSubtitleStream(videoPath, streamIndex, outputPath);
                    streamIndex++;
                }
            }
            catch (Exception ex)
            {
                Global.TaskAdmin.Logger.EX_Log($"Subtitle extraction failed for '{videoPath}': {ex.Message}", "ExtractExternalSubtitles");
            }
        }

        /// <summary>
        /// Maps an ffprobe subtitle codec_name to a file extension. Returns empty string for unsupported codecs.
        /// </summary>
        private static string MapSubtitleCodecToExtension(string codecName)
        {
            string codec = codecName.ToLowerInvariant();
            if (codec == "ass" || codec == "ssa")
                return "ass";
            if (codec == "subrip" || codec == "srt")
                return "srt";
            if (codec == "hdmv_pgs_subtitle" || codec == "pgs")
                return "sup";
            if (codec == "dvd_subtitle" || codec == "vobsub")
                return "sub";
            return "sub";
        }

        /// <summary>
        /// Keeps only alphanumeric characters from a language tag so the resulting filename is safe.
        /// </summary>
        private static string SanitizeLanguageCode(string language)
        {
            if (string.IsNullOrWhiteSpace(language))
                return "und";
            StringBuilder sb = new();
            foreach (char c in language)
            {
                if (char.IsLetterOrDigit(c))
                    sb.Append(char.ToLowerInvariant(c));
            }
            string result = sb.ToString();
            return string.IsNullOrEmpty(result) ? "und" : result;
        }

        /// <summary>
        /// Runs ffmpeg to extract one subtitle stream (by relative subtitle index) to the given path.
        /// Failures are logged; the method does not throw.
        /// </summary>
        private static void ExtractSingleSubtitleStream(string videoPath, int subtitleStreamIndex, string outputPath)
        {
            try
            {
                if (File.Exists(outputPath))
                    File.Delete(outputPath);

                using Process p = new();
                p.StartInfo.FileName = "ffmpeg";
                p.StartInfo.Arguments = $"-i \"{videoPath}\" -map 0:s:{subtitleStreamIndex} -c copy -y \"{outputPath}\"";
                p.StartInfo.RedirectStandardOutput = true;
                p.StartInfo.RedirectStandardError = true;
                p.StartInfo.UseShellExecute = false;
                p.StartInfo.CreateNoWindow = true;
                p.Start();
                _ = p.StandardOutput.ReadToEnd();
                _ = p.StandardError.ReadToEnd();
                p.WaitForExit(60000);

                if (p.ExitCode != 0 || !File.Exists(outputPath))
                {
                    Global.TaskAdmin.Logger.EX_Log($"Failed to extract subtitle stream {subtitleStreamIndex} from '{videoPath}' to '{outputPath}' (exit {p.ExitCode})", "ExtractSingleSubtitleStream");
                }
                else
                {
                    Global.TaskAdmin.Logger.Log($"Extracted subtitle stream {subtitleStreamIndex} to '{outputPath}'", "ExtractExternalSubtitles");
                }
            }
            catch (Exception ex)
            {
                Global.TaskAdmin.Logger.EX_Log($"Subtitle stream extraction exception for '{videoPath}' stream {subtitleStreamIndex}: {ex.Message}", "ExtractSingleSubtitleStream");
            }
        }

        /// <summary>
        /// Returns true when a matching verification marker exists for <paramref name="videoPath"/>
        /// and the recorded size, UTC mtime, and codec still match the current file and the
        /// current PreferredVideoCodec. This lets the periodic scanner skip already-confirmed
        /// files without calling ffprobe again.
        /// </summary>
        public static bool IsFileVerifiedPreferredCodec(string videoPath)
        {
            if (string.IsNullOrWhiteSpace(videoPath) || !File.Exists(videoPath))
                return false;

            string markerPath = videoPath + Settings.VerifiedH264MarkerSuffix;
            if (!File.Exists(markerPath))
                return false;

            try
            {
                FileInfo fi = new FileInfo(videoPath);
                long expectedSize = -1;
                long expectedMtimeTicks = -1;
                string recordedCodec = string.Empty;

                foreach (string line in File.ReadLines(markerPath))
                {
                    if (line.StartsWith("size=", StringComparison.Ordinal))
                        _ = long.TryParse(line.AsSpan(5), out expectedSize);
                    else if (line.StartsWith("mtime=", StringComparison.Ordinal))
                        _ = long.TryParse(line.AsSpan(6), out expectedMtimeTicks);
                    else if (line.StartsWith("codec=", StringComparison.Ordinal))
                        recordedCodec = line.Substring(6).Trim();
                }

                string preferred = NormalizePreferredCodec(Settings.PreferredVideoCodec);
                // Backward compatibility: markers written before the codec line existed are treated
                // as h264. A missing or mismatched codec invalidates the marker when the preference
                // is hevc (or any non-h264).
                bool codecMatches = string.IsNullOrEmpty(recordedCodec)
                    ? preferred.Equals("h264", StringComparison.OrdinalIgnoreCase)
                    : recordedCodec.Equals(preferred, StringComparison.OrdinalIgnoreCase);

                return expectedSize == fi.Length
                    && expectedMtimeTicks == fi.LastWriteTimeUtc.Ticks
                    && codecMatches;
            }
            catch (Exception ex)
            {
                Global.TaskAdmin.Logger.Debug_Log($"IsFileVerifiedPreferredCodec failed for '{videoPath}': {ex.Message}", "IsFileVerifiedPreferredCodec");
                return false;
            }
        }

        /// <summary>
        /// True when the verification marker is valid for the current file and also records that the
        /// file passed the completeness check against its source. Markers written by earlier versions
        /// only checked the codec, and were also written for truncated files, so they do not count.
        /// </summary>
        public static bool IsFileVerifiedCompleteEncode(string videoPath)
        {
            if (!IsFileVerifiedPreferredCodec(videoPath))
                return false;

            string markerPath = videoPath + Settings.VerifiedH264MarkerSuffix;
            try
            {
                foreach (string line in File.ReadLines(markerPath))
                {
                    if (line.Trim().Equals(CompleteEncodeMarkerLine, StringComparison.Ordinal))
                        return true;
                }
                return false;
            }
            catch (IOException ex)
            {
                Global.TaskAdmin.Logger.Debug_Log($"IsFileVerifiedCompleteEncode could not read '{markerPath}', treating the file as unverified: {ex.Message}", "IsFileVerifiedCompleteEncode");
                return false;
            }
        }

        /// <summary>
        /// Writes (or overwrites) a small sidecar marker next to the video that records
        /// its current size, UTC last-write time, and the preferred codec. Subsequent scans
        /// can then skip the expensive ffprobe call as long as the file has not been replaced
        /// or modified and the preferred codec has not changed.
        /// Best-effort: failures are logged but never throw.
        /// </summary>
        /// <param name="encodeCompletenessVerified">
        /// True only when the file was also checked to cover its whole source. Recorded so
        /// IsFileVerifiedCompleteEncode can trust the marker without probing again.
        /// </param>
        public static void MarkFileAsVerifiedPreferredCodec(string videoPath, bool encodeCompletenessVerified = false)
        {
            if (string.IsNullOrWhiteSpace(videoPath) || !File.Exists(videoPath))
                return;

            try
            {
                FileInfo fi = new FileInfo(videoPath);
                string markerPath = videoPath + Settings.VerifiedH264MarkerSuffix;
                string preferred = NormalizePreferredCodec(Settings.PreferredVideoCodec);
                string content =
                    $"size={fi.Length}{Environment.NewLine}" +
                    $"mtime={fi.LastWriteTimeUtc.Ticks}{Environment.NewLine}" +
                    $"codec={preferred}{Environment.NewLine}";
                if (encodeCompletenessVerified)
                    content += CompleteEncodeMarkerLine + Environment.NewLine;
                File.WriteAllText(markerPath, content);
            }
            catch (Exception ex)
            {
                Global.TaskAdmin.Logger.Debug_Log($"MarkFileAsVerifiedPreferredCodec failed for '{videoPath}': {ex.Message}", "MarkFileAsVerifiedPreferredCodec");
            }
        }

        /// <summary>
        /// Writes a sidecar marker named {video}.nonpreferred next to the finalized episode file
        /// when the episode was chosen from the secondary (non-preferred) language.
        /// Best-effort: failures are logged but never throw. Called after the final video exists.
        /// </summary>
        public static void WriteNonPreferredLanguageMarker(EpisodeToDownload episode)
        {
            if (episode == null || !episode.IsNonPreferredLanguage) return;

            try
            {
                foreach (string ext in sourceArray)
                {
                    string finalPath = episode.GetEpisodeFilePathWitoutExtension() + ext;
                    if (!File.Exists(finalPath)) continue;

                    string markerPath = finalPath + ".nonpreferred";
                    File.WriteAllText(markerPath, "nonpreferred");
                    Global.TaskAdmin.Logger.Log(
                        $"Wrote non-preferred language marker for '{episode.Name}' at '{markerPath}'.",
                        "WriteNonPreferredLanguageMarker");
                    return;
                }
            }
            catch (Exception ex)
            {
                Global.TaskAdmin.Logger.EX_Log(
                    $"Failed to write nonpreferred marker for '{episode.Name}': {ex.Message}",
                    "WriteNonPreferredLanguageMarker");
            }
        }

        /// <summary>
        /// Normalizes the preferred-codec setting to the exact string ffprobe returns
        /// ("h264" or "hevc"). Unknown values fall back to "h264".
        /// </summary>
        private static string NormalizePreferredCodec(string? codec)
        {
            if (string.IsNullOrWhiteSpace(codec))
                return "h264";

            string normalized = codec.Trim().ToLowerInvariant();
            if (normalized == "hevc" || normalized == "h265" || normalized == "h.265")
                return "hevc";

            return "h264";
        }

        public void CleanEncodedFiles()
        {
            try
            {
                foreach (KeyValuePair<string, EpisodeToDownload> pair in Episodes)
                {
                    if (!pair.Value.EpisodeState.Equals(EpisodeToDownload.State.EncodedSeeding) && !pair.Value.EpisodeState.Equals(EpisodeToDownload.State.EncodedFound)) continue;
                    EpisodeToDownload episode = pair.Value;

                    // Never delete the source of an encode that did not finish. An interrupted encode can
                    // leave state.Encoded* and a truncated final file behind.
                    if (!IsSourceSafeToClean(episode))
                    {
                        ResetIncompleteEncode(episode, "the final file is missing or incomplete, so the source is kept");
                        continue;
                    }

                    TimeSpan spannedTime = DateTime.Now - episode.StateTime;

                    // Worker-finished (or found-on-disk) encodes have no torrent to seed.
                    // Promote to EncodedFound and clean immediately — do not wait for ratio/time.
                    bool noTorrent = episode.TorrentManager == null || string.IsNullOrWhiteSpace(episode.TorrentName);
                    if (noTorrent)
                    {
                        lock (episode)
                        {
                            if (episode.EpisodeState != State.EncodedFound)
                                episode.SetState(State.EncodedFound);
                            episode.StatusPercentage = 100;
                            episode.StatusDescription = "Encoded-Found";
                        }
                    }
                    else if (episode.TorrentManager != null)
                    {
                        double ratio = episode.GetTorrentRatio();

                        if (Settings.UseRatio)
                        {
                            if (ratio < Settings.SeedingRatio)
                            {
                                if (spannedTime.TotalHours < Settings.SeedingTimeHours) continue;
                            }
                        }
                        else
                        {
                            if (spannedTime.TotalHours < Settings.SeedingTimeHours) continue;
                        }

                        try
                        {
                            _ = episode.TorrentManager.StopAsync();
                        }
                        catch (Exception ex)
                        {
                            Debug.WriteLine(ex.Message);
                        }
                    }

                    int tries = 1;
                    const int maxTries = 5;
                    DirectoryInfo torrentTempDir = new(episode.GetTempDownloadPath());
                    while (torrentTempDir.Exists && tries <= maxTries)
                    {
                        try
                        {
                            lock (episode)
                            {
                                episode.StatusDescription = "Cleaning - Try " + tries.ToString();
                                episode.StatusPercentage = 100;
                            }

                            torrentTempDir.Delete(true);
                        }
                        catch (Exception ex)
                        {
                            Global.TaskAdmin.Logger.EX_Log($"Failed to clean file: {ex.Message}", "CleanEncodedFiles");
                            Thread.Sleep(2000);
                        }
                        tries++;
                        torrentTempDir.Refresh();
                    }

                    // Always drop from the live list once cleanup was attempted so worker
                    // results do not stick at 0% in the status/web table forever.
                    Episodes.Remove(episode.Name);
                    return;
                }
            }
            catch (Exception ex)
            {
                Global.TaskAdmin.Logger.EX_Log(ex.Message, "CleanEncodedFiles");
            }

        }


        /// <summary>
        /// Encodes the source of an episode to its final file. Returns true only when the final file is a
        /// complete encode. The source inside the .temp folder is never deleted here.
        /// </summary>
        /// <remarks>
        /// How it works: ffmpeg writes to an in-progress name that no scanner treats as a video. After a
        /// clean exit the output is checked against the source duration, optionally optimized with
        /// mkvmerge, and renamed to the final name as the last step. An interrupted run therefore leaves
        /// only an in-progress file, which the next run deletes.
        /// </remarks>
        public bool ConvertFile(EpisodeToDownload episode, string filetoConvert)
        {
            string extensionToUse = Settings.GetPreferredContainerExtension();
            if (!File.Exists(filetoConvert))
                return false;
            string finalEpisodeName = episode.GetEpisodeFilePathWitoutExtension() + extensionToUse;
            string tempFolder = episode.GetTempDownloadPath();

            // Another instance (or a previous run) already produced a complete final.
            // Skip re-encoding and let the caller advance the episode state.
            if (EncodeVerification.IsFinalEncodeComplete(finalEpisodeName, filetoConvert))
            {
                WriteNonPreferredLanguageMarker(episode);
                ExtractExternalSubtitles(finalEpisodeName);
                return true;
            }

            // A claim left by an encoder that is no longer running (crash, service stop) must not block the retry.
            EncodingClaim.ReleaseAbandoned(tempFolder);

            // Claim this episode so remote workers skip it. If someone else already holds
            // a fresh claim, abort and let StartConversions show remote progress instead.
            if (EncodingClaim.TryAcquire(tempFolder, episode.Name, filetoConvert, "Re-Encoding") == null)
            {
                Global.TaskAdmin.Logger.Log($"ConvertFile skipped '{episode.Name}': claimed by another worker.", "ConvertFile");
                return false;
            }

            // The claim is ours, so a file at the final name is output of an interrupted or wrong-codec
            // encode, and in-progress files are leftovers. The source inside the .temp folder is kept.
            if (File.Exists(finalEpisodeName))
            {
                Global.TaskAdmin.Logger.Log($"Removing incomplete or wrong-codec output '{finalEpisodeName}' before re-encoding.", "ConvertFile");
                EncodeVerification.DeleteEncoderOutput(finalEpisodeName);
            }
            EncodeVerification.DeleteLeftoverWorkFiles(finalEpisodeName);

            string inProgressName = EncodeVerification.GetInProgressPath(finalEpisodeName);
            string args = "-nostdin -progress pipe:1 ";
            if (Settings.UseTranscodingHWAccel)
            {
                args += "-hwaccel auto ";
            }
            // A container option is required because the in-progress name has no video extension to infer it
            // from. One already set with -f in OutputTranscodeCommandLineArguments is kept as it is.
            args += "-i \"" + filetoConvert + "\" -y " + Settings.OutputTranscodeCommandLineArguments
                + EncodeVerification.GetContainerArgument(Settings.OutputTranscodeCommandLineArguments, extensionToUse)
                + " \"" + inProgressName + "\"";
            lock (episode)
            {
                episode.SetState(EpisodeToDownload.State.ReEncoding);
                episode.StatusPercentage = 0;
                episode.StatusDescription = "Re-Encoding";
            }

            // Duration from ffprobe so progress does not depend on parsing the stderr banner.
            double? sourceSeconds = EncodeVerification.ProbeDurationSeconds(filetoConvert);
            EncodeProgressTracker progressTracker = new(sourceSeconds ?? 0);

            bool ffmpegOk = false;
            Timer claimHeartbeat = StartClaimHeartbeat(tempFolder, progressTracker, "Encoding");
            try
            {
                using Process p = new();
                p.StartInfo.UseShellExecute = false;
                p.StartInfo.FileName = "ffmpeg";
                p.StartInfo.Arguments = args;
                p.StartInfo.RedirectStandardError = true;
                p.StartInfo.RedirectStandardOutput = true;
                p.StartInfo.CreateNoWindow = true;
                p.OutputDataReceived += (o, e) => FFmpegOutputReceived(e, episode, progressTracker);
                p.ErrorDataReceived += (o, e) => FFmpegOutputReceived(e, episode, progressTracker);
                p.Start();
                p.BeginOutputReadLine();
                p.BeginErrorReadLine();
                p.WaitForExit();

                if (p.ExitCode != 0)
                {
                    Global.TaskAdmin.Logger.EX_Log("Exit code '" + p.ExitCode + "' on ffmpeg for '" + finalEpisodeName + "'. Conversion failed.", "ConvertFile");
                    Global.TaskAdmin.Logger.EX_Log($"Full command line: ffmpeg {args}", "ConvertFile");
                }
                else
                {
                    ffmpegOk = true;
                }
            }
            catch (Exception ex)
            {
                // Most common: ffmpeg not installed / not on PATH
                Global.TaskAdmin.Logger.EX_Log($"ffmpeg failed to start or crashed for '{finalEpisodeName}': {ex.Message}", "ConvertFile");
                Global.TaskAdmin.Logger.EX_Log($"Full command line: ffmpeg {args}", "ConvertFile");
            }
            finally
            {
                StopClaimHeartbeat(claimHeartbeat);
            }

            if (!ffmpegOk)
            {
                FailConversion(episode, tempFolder, inProgressName, "encode failed");
                return false;
            }

            // A clean exit is not enough on its own: verify the output covers the whole source.
            if (!EncodeVerification.IsEncodeOutputComplete(inProgressName, filetoConvert, acceptUnknownSourceDuration: true))
            {
                Global.TaskAdmin.Logger.EX_Log($"ffmpeg exited cleanly but the output for '{finalEpisodeName}' is incomplete. Conversion failed.", "ConvertFile");
                FailConversion(episode, tempFolder, inProgressName, "encode incomplete");
                return false;
            }

            string verifiedOutputName = inProgressName;
            if (extensionToUse.TrimStart('.').ToLowerInvariant().Equals("mkv"))
                verifiedOutputName = OptimizeMkv(episode, tempFolder, inProgressName, finalEpisodeName, filetoConvert);

            if (!EncodeVerification.TryPublishEncodedFile(verifiedOutputName, finalEpisodeName))
            {
                FailConversion(episode, tempFolder, verifiedOutputName, "could not rename the encoded file");
                return false;
            }

            MarkFileAsVerifiedPreferredCodec(finalEpisodeName, encodeCompletenessVerified: true);
            WriteNonPreferredLanguageMarker(episode);
            ExtractExternalSubtitles(finalEpisodeName);
            EncodingClaim.Release(tempFolder);
            return true;
        }

        /// <summary>
        /// Remuxes a verified MKV with mkvmerge for faster seeking. Returns the optimized file when it also
        /// passes verification, otherwise the unoptimized input. mkvmerge is optional: a missing tool or a
        /// failed run keeps the ffmpeg output.
        /// </summary>
        private static string OptimizeMkv(EpisodeToDownload episode, string tempFolder, string encodedName, string finalEpisodeName, string sourceName)
        {
            string optimizedName = EncodeVerification.GetOptimizingPath(finalEpisodeName);
            lock (episode)
            {
                episode.StatusDescription = "Optimizing MKV";
                episode.StatusPercentage = 0;
            }

            EncodeProgressTracker progressTracker = new(0);
            bool mkvOk = false;
            Timer claimHeartbeat = StartClaimHeartbeat(tempFolder, progressTracker, "Optimizing MKV");
            try
            {
                using Process mkvProcess = new();
                mkvProcess.StartInfo.UseShellExecute = false;
                mkvProcess.StartInfo.FileName = "mkvmerge";
                mkvProcess.StartInfo.Arguments = "-o \"" + optimizedName + "\" --clusters-in-meta-seek \"" + encodedName + "\"";
                mkvProcess.StartInfo.RedirectStandardError = true;
                mkvProcess.StartInfo.RedirectStandardOutput = true;
                mkvProcess.StartInfo.CreateNoWindow = true;
                mkvProcess.OutputDataReceived += (o, e) => MkvmergeOutputReceived(e, episode, progressTracker);
                mkvProcess.ErrorDataReceived += (o, e) => MkvmergeOutputReceived(e, episode, progressTracker);
                mkvProcess.Start();
                mkvProcess.BeginOutputReadLine();
                mkvProcess.BeginErrorReadLine();
                mkvProcess.WaitForExit();

                lock (episode)
                {
                    episode.StatusDescription = "Finished Optimizing MKV";
                    episode.StatusPercentage = 100;
                }

                if (mkvProcess.ExitCode == 0 && File.Exists(optimizedName))
                {
                    mkvOk = true;
                }
                else
                {
                    Global.TaskAdmin.Logger.EX_Log("Exit code '" + mkvProcess.ExitCode + "' on mkvmerge for '" + optimizedName + "'. Using unoptimized version instead...", "ConvertFile");
                }
            }
            catch (Exception ex)
            {
                // mkvmerge missing from PATH or failed to start — keep the ffmpeg output.
                Global.TaskAdmin.Logger.EX_Log($"mkvmerge unavailable or failed for '{finalEpisodeName}': {ex.Message}. Keeping unoptimized file.", "ConvertFile");
            }
            finally
            {
                StopClaimHeartbeat(claimHeartbeat);
            }

            if (mkvOk && EncodeVerification.IsEncodeOutputComplete(optimizedName, sourceName, acceptUnknownSourceDuration: true))
            {
                EncodeVerification.DeleteEncoderOutput(encodedName);
                return optimizedName;
            }

            if (mkvOk)
                Global.TaskAdmin.Logger.EX_Log($"mkvmerge output for '{finalEpisodeName}' failed verification. Keeping unoptimized file.", "ConvertFile");
            EncodeVerification.DeleteEncoderOutput(optimizedName);
            return encodedName;
        }

        /// <summary>
        /// Cleans up after a failed encode: deletes the encoder output, moves the episode back to
        /// DownloadedSeeding so it can be retried, and releases the claim. The source is kept.
        /// </summary>
        private static void FailConversion(EpisodeToDownload episode, string tempFolder, string encoderOutputName, string reason)
        {
            EncodeVerification.DeleteEncoderOutput(encoderOutputName);
            // Reset state so the episode can be retried later instead of staying stuck in ReEncoding.
            lock (episode)
            {
                episode.SetState(EpisodeToDownload.State.DownloadedSeeding);
                episode.StatusDescription = $"Downloaded-Seeding ({reason})";
                episode.StatusPercentage = 100;
            }
            EncodingClaim.Release(tempFolder);
        }

        /// <summary>
        /// Starts a timer that writes the current progress and a fresh heartbeat into the episode's claim
        /// while an external tool runs. The heartbeat therefore stays fresh even when the tool prints
        /// nothing this program can parse, and a live encode is never mistaken for an abandoned one.
        /// </summary>
        private static Timer StartClaimHeartbeat(string tempFolder, EncodeProgressTracker progressTracker, string status)
        {
            TimeSpan interval = TimeSpan.FromSeconds(ClaimHeartbeatIntervalSeconds);
            return new Timer(_ => EncodingClaim.UpdateProgress(tempFolder, progressTracker.LastPercentage, status), null, TimeSpan.Zero, interval);
        }

        /// <summary>
        /// Stops a claim heartbeat and waits for a running callback, so no heartbeat is written after the claim is released.
        /// </summary>
        private static void StopClaimHeartbeat(Timer claimHeartbeat)
        {
            using ManualResetEvent stopped = new(false);
            if (claimHeartbeat.Dispose(stopped))
                stopped.WaitOne(TimeSpan.FromSeconds(10));
        }

        /// <summary>
        /// Handles one ffmpeg output line during ConvertFile: feeds it to the encode's own progress tracker
        /// and updates the episode status when progress moved.
        /// </summary>
        private static void FFmpegOutputReceived(DataReceivedEventArgs e, EpisodeToDownload episode, EncodeProgressTracker progressTracker)
        {
            double? percentage = progressTracker.ReadLine(e.Data);
            if (percentage == null) return;

            lock (episode)
            {
                episode.StatusPercentage = (double)percentage;
                episode.StatusDescription = "Encoding";
            }
        }

        /// <summary>
        /// Handles one mkvmerge output line: "Progress: NN%" updates the status, "Error:" lines are logged.
        /// </summary>
        private static void MkvmergeOutputReceived(DataReceivedEventArgs e, EpisodeToDownload episode, EncodeProgressTracker progressTracker)
        {
            if (e.Data == null) return;
            string text = e.Data.Trim();

            if (text.StartsWith("Progress:", StringComparison.OrdinalIgnoreCase))
            {
                string percentText = text["Progress:".Length..].Trim().TrimEnd('%');
                if (!double.TryParse(percentText, NumberStyles.Float, CultureInfo.InvariantCulture, out double parsedPercentage)) return;

                double percentage = progressTracker.SetPercentage(parsedPercentage);
                lock (episode)
                {
                    episode.StatusPercentage = percentage;
                    episode.StatusDescription = "Optimizing MKV"; //Percentage is shown in the web ui table and console app table.
                }
            }
            else if (text.StartsWith("Error:", StringComparison.OrdinalIgnoreCase))
            {
                Global.TaskAdmin.Logger.EX_Log("mkvmerge error: " + text, "MkvmergeOutputReceived");
            }
        }

        public static ulong GetCurrentFrameFromLine(string line)
        {
            Match match = FFmpegFrameRegex().Match(line);
            if (match.Success && ulong.TryParse(match.Groups[1].Value, out ulong frame))
            {
                //Console.WriteLine("Parsed current frame:" + frame);
                return frame;

            }
            //Console.WriteLine("Could not parse current frame, line: " + line);
            return 0;
        }

        public static ulong GetNumberOfFramesFromLine(string line)
        {
            string[] parts = line.Split(' ');
            if (ulong.TryParse(parts[^1].Trim(), out ulong frames))
            {
                return frames;
            }
            return 0;
        }

        public static Tuple<TimeSpan, decimal> GetCurrentTimeAndSpeed(string line)
        {
            Match m = FFmpegTimeSpeedRegex().Match(line);
            if (!m.Success)
                return new Tuple<TimeSpan, decimal>(new TimeSpan(0), 0M);
            string t = m.Groups[1].Value;
            string[] tim = t.Split(['.', ':']);
            TimeSpan span = new(0, int.Parse(tim[0]), int.Parse(tim[1]), int.Parse(tim[2]), int.Parse(tim[3]) * 10);
            string s = m.Groups[2].Value;
            decimal spd = decimal.Parse(s);
            return new Tuple<TimeSpan, decimal>(span, spd);
        }

        public static TimeSpan GetDurationFromStderr(string line)
        {
            Match m = FFmpegDurationRegex().Match(line);
            if (m.Success)
            {
                string t = m.Groups[2].Value;
                string[] tim = t.Split(['.', ':']);
                TimeSpan span = new(0, int.Parse(tim[0]), int.Parse(tim[1]), int.Parse(tim[2]), int.Parse(tim[3]) * 10);
                return span;
            }
            else
                return new TimeSpan(0);
        }

        private static void TorrentStateChangedDelegate(TorrentStateChangedEventArgs e, EpisodeToDownload episode)
        {
            if (e.NewState == TorrentState.Seeding)
            {
                lock (episode)
                {
                    // Do not demote an episode that is already encoded and seeding.
                    // A resumed encoded torrent must stay EncodedSeeding so it seeds to ratio
                    // instead of being adopted as a worker encode.
                    if (episode.EpisodeState == State.EncodedSeeding || episode.EpisodeState == State.EncodedFound)
                    {
                        episode.StatusPercentage = 100;
                        return;
                    }
                    if (episode.ResumeAsEncodedSeeding)
                    {
                        episode.SetState(State.EncodedSeeding);
                        episode.StatusDescription = "Encoded-Seeding";
                        episode.StatusPercentage = 100;
                        return;
                    }
                    episode.SetState(EpisodeToDownload.State.DownloadedSeeding);
                    episode.StatusDescription = "Downloaded-Seeding";
                    episode.StatusPercentage = 100;
                }
            }
            else
            {
                lock (episode)
                {
                    episode.StatusDescription = e.NewState.ToString();
                }
            }
        }

        private static void TorrentConnectionSuccessfulDelegate(PeerConnectedEventArgs e, EpisodeToDownload episode)
        {
            Debug.WriteLine($"Episode {episode.Name} Torrent { e.TorrentManager?.Torrent?.Name} Connection to peer successful: {e.Peer.Uri}");
        }
        private static void TorrentConnectionAttemptFailedDelegate(ConnectionAttemptFailedEventArgs e, EpisodeToDownload episode)
        {
            Debug.WriteLine($"Episode {episode.Name} Torrent {e.TorrentManager?.Torrent?.Name} Connection failed: {e.Peer.ConnectionUri} - {e.Reason}");
        }
        private static void TorrentPieceHashedDelegate(PieceHashedEventArgs e, EpisodeToDownload episode)
        {
            Debug.WriteLine($"Torrent {e.TorrentManager?.Torrent?.Name} Piece Hashed: {e.PieceIndex} - {(e.HashPassed ? "Pass" : "Fail")}");
            if (e.TorrentManager == null) return;
            if (!e.TorrentManager.State.Equals(TorrentState.Seeding))
            {
                lock (episode)
                {
                    episode.StatusPercentage = Convert.ToInt32(e.TorrentManager.Progress);
                }
            }

        }
    }
}