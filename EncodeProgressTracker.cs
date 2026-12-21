using System.Globalization;
using System.Text.RegularExpressions;

namespace AniDownloaderTerminal
{
    /// <summary>
    /// Turns ffmpeg output lines into an encode percentage for one encode. Each encode gets its own
    /// tracker, so concurrent encodes or scans cannot overwrite each other's duration or position.
    /// </summary>
    /// <remarks>
    /// How it works: reads both the machine-readable "-progress" lines on stdout (out_time_us=, frame=,
    /// progress=end) and the human stats lines on stderr (time=, frame=). Time-based progress is used
    /// when the source duration is known, either from ffprobe or from the stderr "Duration:" banner.
    /// Frame-based progress is the fallback when ffmpeg reports time=N/A and the source has a
    /// NUMBER_OF_FRAMES tag. The speed field is not needed, so a missing or oddly formatted speed
    /// cannot block progress.
    /// </remarks>
    public sealed partial class EncodeProgressTracker
    {
        private readonly object progressLock = new();
        private double totalSeconds;
        private ulong totalFrames;
        private bool videoStreamSeen;
        private double lastPercentage;

        /// <param name="totalSeconds">Source duration from ffprobe, or 0 when unknown.</param>
        public EncodeProgressTracker(double totalSeconds)
        {
            this.totalSeconds = totalSeconds > 0 ? totalSeconds : 0;
        }

        /// <summary>
        /// Last computed percentage, 0 to 100.
        /// </summary>
        public double LastPercentage
        {
            get
            {
                lock (progressLock)
                {
                    return lastPercentage;
                }
            }
        }

        // "out_time_us=3910000" or "out_time_ms=3910000" from -progress. Both are microseconds in ffmpeg.
        [GeneratedRegex(@"^out_time_(?:us|ms)=(\d+)$")]
        private static partial Regex ProgressOutTimeRegex();

        // "time=00:00:03.91" from the stats line; hours may have more than two digits. N/A does not match.
        [GeneratedRegex(@"time=\s*(\d+):(\d{2}):(\d{2}(?:\.\d+)?)")]
        private static partial Regex StatsTimeRegex();

        // "frame=   94" from the stats line or "frame=94" from -progress.
        [GeneratedRegex(@"^frame=\s*(\d+)")]
        private static partial Regex FrameRegex();

        // "Duration: 00:23:42.42," banner of the input file.
        [GeneratedRegex(@"Duration:\s*(\d+):(\d{2}):(\d{2}(?:\.\d+)?)")]
        private static partial Regex DurationBannerRegex();

        // "NUMBER_OF_FRAMES: 34000" or "NUMBER_OF_FRAMES-eng: 34000" stream tag.
        [GeneratedRegex(@"NUMBER_OF_FRAMES(?:-\w+)?\s*:\s*(\d+)")]
        private static partial Regex NumberOfFramesRegex();

        /// <summary>
        /// Reads one output line. Returns the new percentage when the line moved progress, otherwise null.
        /// </summary>
        public double? ReadLine(string? line)
        {
            if (string.IsNullOrWhiteSpace(line))
                return null;

            string text = line.Trim();
            lock (progressLock)
            {
                ReadStreamInformation(text);

                if (text.Equals("progress=end", StringComparison.Ordinal))
                    return SetPercentage(100);

                double? positionSeconds = ParsePositionSeconds(text);
                if (positionSeconds != null && totalSeconds > 0)
                    return SetPercentage((double)positionSeconds * 100D / totalSeconds);

                Match frameMatch = FrameRegex().Match(text);
                if (frameMatch.Success && totalFrames > 0 && ulong.TryParse(frameMatch.Groups[1].Value, out ulong currentFrame))
                    return SetPercentage(currentFrame * 100D / totalFrames);

                return null;
            }
        }

        /// <summary>
        /// Picks up the source duration and frame count from the stderr banner when ffprobe did not provide them.
        /// </summary>
        private void ReadStreamInformation(string text)
        {
            if (totalSeconds <= 0)
            {
                Match durationMatch = DurationBannerRegex().Match(text);
                if (durationMatch.Success)
                    totalSeconds = ToSeconds(durationMatch);
            }

            if (text.StartsWith("Stream #", StringComparison.Ordinal) && text.Contains(" Video:", StringComparison.Ordinal))
                videoStreamSeen = true;

            if (videoStreamSeen && totalFrames == 0)
            {
                Match framesMatch = NumberOfFramesRegex().Match(text);
                if (framesMatch.Success && ulong.TryParse(framesMatch.Groups[1].Value, out ulong frames))
                    totalFrames = frames;
            }
        }

        /// <summary>
        /// Returns the encoded position in seconds from a -progress or stats line, or null when the line has none.
        /// </summary>
        private static double? ParsePositionSeconds(string text)
        {
            Match outTimeMatch = ProgressOutTimeRegex().Match(text);
            if (outTimeMatch.Success && long.TryParse(outTimeMatch.Groups[1].Value, out long microseconds) && microseconds > 0)
                return microseconds / 1_000_000D;

            Match statsTimeMatch = StatsTimeRegex().Match(text);
            if (statsTimeMatch.Success)
            {
                double seconds = ToSeconds(statsTimeMatch);
                if (seconds > 0)
                    return seconds;
            }

            return null;
        }

        private static double ToSeconds(Match hoursMinutesSecondsMatch)
        {
            double hours = double.Parse(hoursMinutesSecondsMatch.Groups[1].Value, CultureInfo.InvariantCulture);
            double minutes = double.Parse(hoursMinutesSecondsMatch.Groups[2].Value, CultureInfo.InvariantCulture);
            double seconds = double.Parse(hoursMinutesSecondsMatch.Groups[3].Value, CultureInfo.InvariantCulture);
            return hours * 3600D + minutes * 60D + seconds;
        }

        /// <summary>
        /// Stores a percentage (clamped to 0-100, truncated to two decimals) and returns it.
        /// Used directly for tools such as mkvmerge that print their own percentage.
        /// </summary>
        public double SetPercentage(double percentage)
        {
            double clamped = Math.Clamp(percentage, 0D, 100D);
            double truncated = Math.Truncate(clamped * 100D) / 100D;
            lock (progressLock)
            {
                lastPercentage = truncated;
            }
            return truncated;
        }
    }
}
