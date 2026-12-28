using System.Diagnostics;
using System.Globalization;

namespace AniDownloaderTerminal
{
    /// <summary>
    /// Decides whether an encoded episode file is complete before it is marked as verified,
    /// adopted as finished, or allowed to replace its source.
    /// </summary>
    /// <remarks>
    /// How it works: an encode that is cut off (service stop, crash, reboot) leaves a file that still
    /// probes as the preferred codec, so the codec alone does not prove the encode finished. Encoders
    /// write to an in-progress name that no scanner treats as a video, the timestamp of the last video
    /// packet in the output is compared with the source video stream duration, and only then is the file
    /// renamed to its final name. The container duration is not used for either side: a longer audio track
    /// can make the container outlast the picture, and ffmpeg's Matroska muxer records the expected
    /// duration while writing, so a truncated file reports the full length. A successful check is recorded
    /// in the verification marker so later scans do not call ffprobe again.
    /// </remarks>
    public static class EncodeVerification
    {
        /// <summary>
        /// Suffix of the ffmpeg output while the encode is running. It is not a video extension,
        /// so a file left behind by an interrupted encode is never mistaken for a finished episode.
        /// </summary>
        public const string InProgressSuffix = ".encoding";

        /// <summary>
        /// Suffix of the mkvmerge-optimized copy before it replaces the final file.
        /// </summary>
        public const string OptimizingSuffix = ".optimizing";

        /// <summary>
        /// Suffix of the mkvmerge output written by earlier versions. Only removed as a leftover.
        /// </summary>
        private const string LegacyOptimizingSuffix = ".temp.mkv";

        /// <summary>
        /// Smallest allowed shortfall between source and output duration, in seconds.
        /// Covers container rounding and dropped trailing frames.
        /// </summary>
        private const double MinimumDurationToleranceSeconds = 2.0;

        /// <summary>
        /// Allowed shortfall as a fraction of the source duration (1%).
        /// </summary>
        private const double DurationToleranceFraction = 0.01;

        /// <summary>
        /// Length of the tail, in seconds, that is read to find the last video packet of a file whose
        /// expected length is known. Keeps the check cheap for complete files with a seek index.
        /// </summary>
        private const double LastPacketScanWindowSeconds = 120.0;

        public static string GetInProgressPath(string finalPath) => finalPath + InProgressSuffix;

        public static string GetOptimizingPath(string finalPath) => finalPath + OptimizingSuffix;

        /// <summary>
        /// Returns the ffmpeg muxer for a final episode extension. Needed because the in-progress
        /// file name no longer ends in a video extension, so ffmpeg cannot infer the container.
        /// </summary>
        /// <exception cref="NotSupportedException">
        /// The extension is not an output format this program writes and the transcode arguments do not set -f.
        /// </exception>
        private static string GetMuxerForExtension(string extension)
        {
            string normalized = extension.TrimStart('.').ToLowerInvariant();
            if (normalized == "mkv")
                return "matroska";
            if (normalized == "mp4")
                return "mp4";

            throw new NotSupportedException($"No ffmpeg muxer is configured for output extension '{extension}'.");
        }

        /// <summary>
        /// Returns " -f &lt;muxer&gt;" for the in-progress output, whose name has no video extension for ffmpeg
        /// to infer the container from, or an empty string when the transcode arguments already set -f.
        /// </summary>
        /// <param name="transcodeArguments">Settings.OutputTranscodeCommandLineArguments. A -f in it is kept as the user's choice.</param>
        /// <param name="extension">Extension of the final episode file, used to pick the muxer when no -f is set.</param>
        public static string GetContainerArgument(string? transcodeArguments, string extension)
        {
            if (HasContainerOption(transcodeArguments))
                return string.Empty;

            return " -f " + GetMuxerForExtension(extension);
        }

        /// <summary>
        /// True when the arguments contain -f as a standalone option token.
        /// </summary>
        /// <remarks>
        /// How it works: splits the arguments on whitespace outside quotes, so a -f inside a quoted filter
        /// such as -vf "drawtext=text='-f'" is ignored. Only the exact tokens -f and -f=&lt;fmt&gt; count;
        /// options that merely start with -f, such as -filter, -fflags, -frames, -fps_mode, -force_key_frames
        /// or a per-stream -f:v, do not.
        /// </remarks>
        public static bool HasContainerOption(string? arguments)
        {
            if (string.IsNullOrWhiteSpace(arguments))
                return false;

            // A token that contains quotes, such as the '-f' in -vf '-f', is a quoted value, not an option.
            List<string> unquotedTokens = [];
            System.Text.StringBuilder current = new();
            bool currentHasContent = false;
            bool currentQuoted = false;
            char quote = '\0';
            foreach (char character in arguments)
            {
                if (quote != '\0')
                {
                    if (character == quote)
                        quote = '\0';
                    else
                        current.Append(character);
                    currentQuoted = true;
                }
                else if (character == '"' || character == '\'')
                {
                    quote = character;
                    currentHasContent = true;
                    currentQuoted = true;
                }
                else if (char.IsWhiteSpace(character))
                {
                    if (currentHasContent && !currentQuoted)
                        unquotedTokens.Add(current.ToString());
                    current.Clear();
                    currentHasContent = false;
                    currentQuoted = false;
                }
                else
                {
                    current.Append(character);
                    currentHasContent = true;
                }
            }
            if (currentHasContent && !currentQuoted)
                unquotedTokens.Add(current.ToString());

            foreach (string token in unquotedTokens)
            {
                if (token == "-f" || token.StartsWith("-f=", StringComparison.Ordinal))
                    return true;
            }

            return false;
        }

        /// <summary>
        /// True when the output duration is within the tolerance of the source duration.
        /// </summary>
        /// <remarks>
        /// How it works: the tolerance is the larger of MinimumDurationToleranceSeconds and
        /// DurationToleranceFraction of the source. Only a shortfall fails; a slightly longer
        /// output (container padding) is accepted.
        /// </remarks>
        public static bool IsDurationComplete(double sourceSeconds, double outputSeconds)
        {
            if (sourceSeconds <= 0 || outputSeconds <= 0)
                return false;

            double toleranceSeconds = Math.Max(MinimumDurationToleranceSeconds, sourceSeconds * DurationToleranceFraction);
            return outputSeconds >= sourceSeconds - toleranceSeconds;
        }

        /// <summary>
        /// Checks that an encoder output uses the preferred codec and covers the whole source video.
        /// The source length is the first video stream duration, falling back to the container duration
        /// when the stream has none. Logs the reason when the output is rejected.
        /// </summary>
        /// <param name="acceptUnknownSourceDuration">
        /// True only right after ffmpeg exited with code 0: the clean exit is then the evidence when the
        /// source has no readable duration. Without it such a source would be re-encoded forever.
        /// </param>
        public static bool IsEncodeOutputComplete(string outputPath, string sourcePath, bool acceptUnknownSourceDuration)
        {
            if (!File.Exists(outputPath))
            {
                Global.TaskAdmin.Logger.Log($"Encode output '{outputPath}' does not exist.", "EncodeVerification");
                return false;
            }

            if (!SeriesDownloader.IsPreferredCodecVideo(outputPath))
            {
                Global.TaskAdmin.Logger.Log($"Encode output '{outputPath}' is not readable as the preferred codec.", "EncodeVerification");
                return false;
            }

            double? sourceSeconds = ProbeVideoStreamDurationSeconds(sourcePath) ?? ProbeDurationSeconds(sourcePath);
            if (sourceSeconds == null && acceptUnknownSourceDuration)
            {
                Global.TaskAdmin.Logger.Log($"Source '{sourcePath}' has no readable video duration. Accepting '{outputPath}' on the clean ffmpeg exit.", "EncodeVerification");
                return true;
            }

            if (sourceSeconds == null)
            {
                Global.TaskAdmin.Logger.EX_Log($"Cannot verify '{outputPath}': the video duration of source '{sourcePath}' could not be read.", "EncodeVerification");
                return false;
            }

            double? outputSeconds = ProbeLastVideoTimestampSeconds(outputPath, sourceSeconds);
            if (outputSeconds == null)
            {
                Global.TaskAdmin.Logger.Log($"Encode output '{outputPath}' has no readable video packets. Treating it as incomplete.", "EncodeVerification");
                return false;
            }

            if (!IsDurationComplete((double)sourceSeconds, (double)outputSeconds))
            {
                Global.TaskAdmin.Logger.Log(
                    $"Encode output '{outputPath}' is incomplete: {outputSeconds:0.0}s of {sourceSeconds:0.0}s from source video '{sourcePath}'.",
                    "EncodeVerification");
                return false;
            }

            return true;
        }

        /// <summary>
        /// True when a final episode file is a complete encode. A marker written after a completeness
        /// check is trusted; otherwise the file is checked against the source and the marker is updated.
        /// </summary>
        /// <param name="finalPath">Final episode file in the series folder.</param>
        /// <param name="sourcePath">Source video inside the .temp folder, or null when no source is left.</param>
        /// <remarks>
        /// How it works: when no source is left there is nothing that a wrong decision could delete, so
        /// the earlier codec-only check is used and a warning is logged.
        /// </remarks>
        public static bool IsFinalEncodeComplete(string finalPath, string? sourcePath)
        {
            if (!File.Exists(finalPath))
                return false;

            if (SeriesDownloader.IsFileVerifiedCompleteEncode(finalPath))
                return true;

            if (sourcePath == null || !File.Exists(sourcePath))
            {
                bool preferredCodec = SeriesDownloader.IsFileVerifiedPreferredCodec(finalPath) || SeriesDownloader.IsPreferredCodecVideo(finalPath);
                if (preferredCodec)
                    Global.TaskAdmin.Logger.Log($"No source left to verify '{finalPath}' against. Accepting it on codec only.", "EncodeVerification");
                return preferredCodec;
            }

            if (!IsEncodeOutputComplete(finalPath, sourcePath, acceptUnknownSourceDuration: false))
                return false;

            SeriesDownloader.MarkFileAsVerifiedPreferredCodec(finalPath, encodeCompletenessVerified: true);
            return true;
        }

        /// <summary>
        /// Renames a verified encoder output to its final name. On Linux and macOS the rename is atomic,
        /// so readers see either no final file or the complete one.
        /// </summary>
        public static bool TryPublishEncodedFile(string verifiedOutputPath, string finalPath)
        {
            try
            {
                File.Move(verifiedOutputPath, finalPath, overwrite: true);
                return true;
            }
            catch (IOException ex)
            {
                Global.TaskAdmin.Logger.EX_Log($"Failed to rename '{verifiedOutputPath}' to '{finalPath}': {ex.Message}", "EncodeVerification");
                return false;
            }
            catch (UnauthorizedAccessException ex)
            {
                Global.TaskAdmin.Logger.EX_Log($"Failed to rename '{verifiedOutputPath}' to '{finalPath}': {ex.Message}", "EncodeVerification");
                return false;
            }
        }

        /// <summary>
        /// Deletes an encoder output that failed verification or is no longer needed, together with its
        /// verification marker. Only call this for encoder outputs, never for a source file.
        /// </summary>
        /// <returns>False when the file could not be deleted and needs manual cleaning.</returns>
        public static bool DeleteEncoderOutput(string outputPath)
        {
            try
            {
                if (File.Exists(outputPath))
                    File.Delete(outputPath);

                string markerPath = outputPath + Settings.VerifiedH264MarkerSuffix;
                if (File.Exists(markerPath))
                    File.Delete(markerPath);

                return true;
            }
            catch (IOException ex)
            {
                Global.TaskAdmin.Logger.EX_Log($"Failed to delete encode output '{outputPath}'. Manual cleaning is necessary: {ex.Message}", "EncodeVerification");
                return false;
            }
            catch (UnauthorizedAccessException ex)
            {
                Global.TaskAdmin.Logger.EX_Log($"Failed to delete encode output '{outputPath}'. Manual cleaning is necessary: {ex.Message}", "EncodeVerification");
                return false;
            }
        }

        /// <summary>
        /// Deletes in-progress and optimizing files left by an earlier encode of the same episode.
        /// Call only while holding the episode's encoding claim.
        /// </summary>
        public static void DeleteLeftoverWorkFiles(string finalPath)
        {
            string[] leftovers = [GetInProgressPath(finalPath), GetOptimizingPath(finalPath), finalPath + LegacyOptimizingSuffix];
            foreach (string leftover in leftovers)
            {
                if (!File.Exists(leftover))
                    continue;

                Global.TaskAdmin.Logger.Log($"Removing leftover from an interrupted encode: '{leftover}'.", "EncodeVerification");
                DeleteEncoderOutput(leftover);
            }
        }

        /// <summary>
        /// Returns the timestamp of the last readable video packet in seconds, or null when no video packet can be read.
        /// </summary>
        /// <param name="expectedSeconds">Expected length (the source video duration). When known, only the tail is read.</param>
        /// <remarks>
        /// How it works: reads packet timestamps of the first video stream and keeps the largest, since
        /// B-frames arrive out of order. A truncated file simply ends early, which is what this detects.
        /// </remarks>
        public static double? ProbeLastVideoTimestampSeconds(string filePath, double? expectedSeconds)
        {
            string readIntervals = string.Empty;
            if (expectedSeconds != null && expectedSeconds > LastPacketScanWindowSeconds)
            {
                double scanStartSeconds = (double)expectedSeconds - LastPacketScanWindowSeconds;
                readIntervals = "-read_intervals " + scanStartSeconds.ToString("0.###", CultureInfo.InvariantCulture) + "% ";
            }

            try
            {
                using Process probe = new();
                probe.StartInfo.FileName = "ffprobe";
                probe.StartInfo.Arguments = $"-v error {readIntervals}-select_streams v:0 -show_entries packet=pts_time -of csv=p=0 \"{filePath}\"";
                probe.StartInfo.UseShellExecute = false;
                probe.StartInfo.RedirectStandardOutput = true;
                probe.StartInfo.RedirectStandardError = true;
                probe.StartInfo.CreateNoWindow = true;
                // A truncated file makes ffprobe print warnings. They are drained so a full stderr pipe cannot block it.
                probe.ErrorDataReceived += (sender, e) => { /* warnings are expected for truncated files */ };
                probe.Start();
                probe.BeginErrorReadLine();

                double? lastTimestamp = null;
                string? line;
                while ((line = probe.StandardOutput.ReadLine()) != null)
                {
                    bool parsed = double.TryParse(line.Trim().TrimEnd(','), NumberStyles.Float, CultureInfo.InvariantCulture, out double timestamp);
                    if (!parsed)
                        continue; // "N/A" for packets without a timestamp

                    if (lastTimestamp == null || timestamp > lastTimestamp)
                        lastTimestamp = timestamp;
                }

                if (!probe.WaitForExit(30000))
                {
                    probe.Kill();
                    Global.TaskAdmin.Logger.EX_Log($"ffprobe timed out reading the packets of '{filePath}'.", "EncodeVerification");
                    return null;
                }

                return lastTimestamp;
            }
            catch (System.ComponentModel.Win32Exception ex)
            {
                // ffprobe missing from PATH or not executable
                Global.TaskAdmin.Logger.EX_Log($"ffprobe could not be started to read '{filePath}': {ex.Message}", "EncodeVerification");
                return null;
            }
        }

        /// <summary>
        /// Reads the first video stream duration with ffprobe. Returns null when it cannot be read.
        /// Prefer this over the container duration for completeness checks: a longer audio track can
        /// make the container outlast the picture, which would reject a fully encoded video.
        /// </summary>
        public static double? ProbeVideoStreamDurationSeconds(string filePath)
        {
            try
            {
                using Process probe = new();
                probe.StartInfo.FileName = "ffprobe";
                probe.StartInfo.Arguments = $"-v error -select_streams v:0 -show_entries stream=duration -of default=noprint_wrappers=1:nokey=1 \"{filePath}\"";
                probe.StartInfo.UseShellExecute = false;
                probe.StartInfo.RedirectStandardOutput = true;
                probe.StartInfo.RedirectStandardError = true;
                probe.StartInfo.CreateNoWindow = true;
                probe.Start();
                string output = probe.StandardOutput.ReadToEnd().Trim();
                // Drain stderr to avoid deadlocks on some platforms
                _ = probe.StandardError.ReadToEnd();
                if (!probe.WaitForExit(30000))
                {
                    probe.Kill();
                    Global.TaskAdmin.Logger.EX_Log($"ffprobe timed out reading the video duration of '{filePath}'.", "EncodeVerification");
                    return null;
                }

                if (probe.ExitCode != 0)
                    return null;

                bool parsed = double.TryParse(output, NumberStyles.Float, CultureInfo.InvariantCulture, out double seconds);
                if (!parsed || seconds <= 0)
                    return null;

                return seconds;
            }
            catch (System.ComponentModel.Win32Exception ex)
            {
                // ffprobe missing from PATH or not executable
                Global.TaskAdmin.Logger.EX_Log($"ffprobe could not be started to read '{filePath}': {ex.Message}", "EncodeVerification");
                return null;
            }
        }

        /// <summary>
        /// Reads the container duration with ffprobe. Returns null when it cannot be read.
        /// </summary>
        public static double? ProbeDurationSeconds(string filePath)
        {
            try
            {
                using Process probe = new();
                probe.StartInfo.FileName = "ffprobe";
                probe.StartInfo.Arguments = $"-v error -show_entries format=duration -of default=noprint_wrappers=1:nokey=1 \"{filePath}\"";
                probe.StartInfo.UseShellExecute = false;
                probe.StartInfo.RedirectStandardOutput = true;
                probe.StartInfo.RedirectStandardError = true;
                probe.StartInfo.CreateNoWindow = true;
                probe.Start();
                string output = probe.StandardOutput.ReadToEnd().Trim();
                // Drain stderr to avoid deadlocks on some platforms
                _ = probe.StandardError.ReadToEnd();
                if (!probe.WaitForExit(30000))
                {
                    probe.Kill();
                    Global.TaskAdmin.Logger.EX_Log($"ffprobe timed out reading the duration of '{filePath}'.", "EncodeVerification");
                    return null;
                }

                if (probe.ExitCode != 0)
                    return null;

                bool parsed = double.TryParse(output, NumberStyles.Float, CultureInfo.InvariantCulture, out double seconds);
                if (!parsed || seconds <= 0)
                    return null;

                return seconds;
            }
            catch (System.ComponentModel.Win32Exception ex)
            {
                // ffprobe missing from PATH or not executable
                Global.TaskAdmin.Logger.EX_Log($"ffprobe could not be started to read '{filePath}': {ex.Message}", "EncodeVerification");
                return null;
            }
        }

        /// <summary>
        /// Returns true when ffprobe cannot obtain a positive container duration for the file
        /// (typical of truncated or otherwise unreadable video files). Returns false when
        /// ffprobe itself cannot be started, so missing tools do not cause files to be quarantined.
        /// </summary>
        public static bool IsVideoFileCorrupted(string filePath)
        {
            try
            {
                using Process probe = new();
                probe.StartInfo.FileName = "ffprobe";
                probe.StartInfo.Arguments = $"-v error -show_entries format=duration -of default=noprint_wrappers=1:nokey=1 \"{filePath}\"";
                probe.StartInfo.UseShellExecute = false;
                probe.StartInfo.RedirectStandardOutput = true;
                probe.StartInfo.RedirectStandardError = true;
                probe.StartInfo.CreateNoWindow = true;
                probe.Start();
                string output = probe.StandardOutput.ReadToEnd().Trim();
                _ = probe.StandardError.ReadToEnd();
                if (!probe.WaitForExit(30000))
                {
                    probe.Kill();
                    Global.TaskAdmin.Logger.EX_Log($"ffprobe timed out probing '{filePath}'.", "IsVideoFileCorrupted");
                    return true;
                }

                if (probe.ExitCode != 0)
                {
                    return true;
                }

                bool parsed = double.TryParse(output, NumberStyles.Float, CultureInfo.InvariantCulture, out double seconds);
                return !parsed || seconds <= 0;
            }
            catch (System.ComponentModel.Win32Exception ex)
            {
                // ffprobe missing from PATH or not executable — do not treat files as corrupted
                Global.TaskAdmin.Logger.EX_Log($"ffprobe could not be started to check '{filePath}': {ex.Message}", "IsVideoFileCorrupted");
                return false;
            }
            catch (Exception ex)
            {
                Global.TaskAdmin.Logger.EX_Log($"Unexpected error probing '{filePath}': {ex.Message}", "IsVideoFileCorrupted");
                return true;
            }
        }
    }
}
