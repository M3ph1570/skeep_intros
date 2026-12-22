using System.Diagnostics;
using System.Numerics;
using Jellyfin.Plugin.NativeIntroSkipper.Configuration;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.NativeIntroSkipper.Services;

public sealed class AudioFingerprint
{
    public uint[] Points { get; init; } = Array.Empty<uint>();

    public double SecondsPerPoint { get; init; } = 0.128;

    public double OffsetSeconds { get; init; }
}

public sealed class AudioFingerprintService
{
    private readonly ILogger<AudioFingerprintService> _logger;

    public AudioFingerprintService(ILogger<AudioFingerprintService> logger)
    {
        _logger = logger;
    }

    public PluginConfiguration Config => Plugin.Instance?.Configuration ?? new PluginConfiguration();

    public async Task<AudioFingerprint?> CreateAsync(string mediaPath, CancellationToken cancellationToken)
    {
        var start = Math.Clamp(Config.AnalysisStartSeconds, 0, 600);
        var minutes = Math.Clamp(Config.AnalysisDurationMinutes, 1, 60);
        var seconds = minutes * 60;
        var threads = Math.Clamp(Config.FFmpegThreads, 1, 16);

        var sourcePath = mediaPath;
        string? extracted = null;
        try
        {
            if (start > 0)
            {
                extracted = await ExtractWindowAsync(mediaPath, start, seconds, threads, cancellationToken).ConfigureAwait(false);
                if (extracted is not null)
                {
                    sourcePath = extracted;
                }
            }

            var fpcalc = FindExecutable("fpcalc");
            if (fpcalc is not null)
            {
                var length = extracted is null && start > 0 ? start + seconds : seconds;
                var raw = await RunAsync(fpcalc, $"-raw -length {length} \"{sourcePath}\"", cancellationToken).ConfigureAwait(false);
                var parsed = ParseFpcalc(raw, length);
                if (parsed is not null)
                {
                    if (extracted is null && start > 0)
                    {
                        parsed = TrimFingerprint(parsed, start, seconds);
                    }

                    if (parsed is not null)
                    {
                        return WithOffset(parsed, start);
                    }
                }
            }

            var pcm = await CreatePcmFingerprintAsync(sourcePath, extracted is null && start > 0 ? start + seconds : seconds, threads, cancellationToken).ConfigureAwait(false);
            if (pcm is null)
            {
                return null;
            }

            if (extracted is null && start > 0)
            {
                pcm = TrimFingerprint(pcm, start, seconds);
            }

            return pcm is null ? null : WithOffset(pcm, start);
        }
        finally
        {
            if (extracted is not null && File.Exists(extracted))
            {
                File.Delete(extracted);
            }
        }
    }

    public (double Start, double End)? FindSharedIntro(AudioFingerprint left, AudioFingerprint right)
    {
        var minSeconds = Math.Max(5, Config.MinIntroDurationSeconds);
        var maxSeconds = Math.Max(minSeconds, Config.MaxIntroDurationSeconds);
        var secondsPerPoint = left.SecondsPerPoint > 0 ? left.SecondsPerPoint : 0.128;
        var minPoints = Math.Max(8, (int)(minSeconds / secondsPerPoint));
        var maxPoints = Math.Max(minPoints, (int)(maxSeconds / secondsPerPoint));

        var bestScore = 0;
        var bestLeft = 0;
        var bestRight = 0;
        var bestLength = 0;

        // Search candidate alignments, then extend the longest matching run.
        var step = Math.Max(1, left.Points.Length / 400);
        for (var i = 0; i < left.Points.Length - minPoints; i += step)
        {
            for (var j = 0; j < right.Points.Length - minPoints; j += step)
            {
                if (!Close(left.Points[i], right.Points[j]))
                {
                    continue;
                }

                var length = 0;
                var misses = 0;
                while (i + length < left.Points.Length && j + length < right.Points.Length && length < maxPoints)
                {
                    if (Close(left.Points[i + length], right.Points[j + length]))
                    {
                        misses = 0;
                    }
                    else if (++misses > 4)
                    {
                        break;
                    }

                    length++;
                }

                length -= misses;
                if (length > bestLength)
                {
                    bestLength = length;
                    bestLeft = i;
                    bestRight = j;
                    bestScore = length;
                }
            }
        }

        if (bestScore < minPoints)
        {
            return null;
        }

        // Use the earlier episode offset as the intro start for this pair.
        var start = (Math.Min(bestLeft, bestRight) * secondsPerPoint) + left.OffsetSeconds;
        var end = start + (bestLength * secondsPerPoint);
        if (end - start < minSeconds || end - start > maxSeconds + 5)
        {
            return null;
        }

        return (start, end);
    }

    private async Task<string?> ExtractWindowAsync(string mediaPath, int startSeconds, int durationSeconds, int threads, CancellationToken cancellationToken)
    {
        var ffmpeg = FindFfmpeg();
        if (ffmpeg is null)
        {
            return null;
        }

        var temp = Path.Combine(Path.GetTempPath(), "nis-win-" + Guid.NewGuid().ToString("N") + ".wav");
        var args = $"-hide_banner -nostdin -threads {threads} -ss {startSeconds} -t {durationSeconds} -i \"{mediaPath}\" -vn -ac 1 -ar 11025 \"{temp}\"";
        await RunAsync(ffmpeg, args, cancellationToken).ConfigureAwait(false);
        return File.Exists(temp) ? temp : null;
    }

    private static AudioFingerprint WithOffset(AudioFingerprint fingerprint, int startSeconds)
        => new()
        {
            Points = fingerprint.Points,
            SecondsPerPoint = fingerprint.SecondsPerPoint,
            OffsetSeconds = startSeconds
        };

    private static AudioFingerprint? TrimFingerprint(AudioFingerprint fingerprint, int startSeconds, int durationSeconds)
    {
        if (fingerprint.SecondsPerPoint <= 0)
        {
            return null;
        }

        var skip = Math.Max(0, (int)Math.Round(startSeconds / fingerprint.SecondsPerPoint));
        var take = Math.Max(16, (int)Math.Round(durationSeconds / fingerprint.SecondsPerPoint));
        if (skip >= fingerprint.Points.Length)
        {
            return null;
        }

        var points = fingerprint.Points.Skip(skip).Take(take).ToArray();
        if (points.Length < 16)
        {
            return null;
        }

        return new AudioFingerprint
        {
            Points = points,
            SecondsPerPoint = fingerprint.SecondsPerPoint
        };
    }

    private async Task<AudioFingerprint?> CreatePcmFingerprintAsync(string mediaPath, int seconds, int threads, CancellationToken cancellationToken)
    {
        var ffmpeg = FindFfmpeg();
        if (ffmpeg is null)
        {
            _logger.LogWarning("Neither fpcalc nor ffmpeg is available");
            return null;
        }

        var temp = Path.Combine(Path.GetTempPath(), "nis-" + Guid.NewGuid().ToString("N") + ".raw");
        try
        {
            var args = $"-hide_banner -nostdin -threads {threads} -t {seconds} -i \"{mediaPath}\" -vn -ac 1 -ar 8000 -f s16le \"{temp}\"";
            await RunAsync(ffmpeg, args, cancellationToken).ConfigureAwait(false);
            if (!File.Exists(temp))
            {
                return null;
            }

            var bytes = await File.ReadAllBytesAsync(temp, cancellationToken).ConfigureAwait(false);
            var samples = bytes.Length / 2;
            if (samples < 8000)
            {
                return null;
            }

            // One point every 128 ms, matching Chromaprint's approximate rate.
            const int hop = 1024;
            var points = new List<uint>();
            for (var offset = 0; offset + hop <= samples; offset += hop)
            {
                long energy = 0;
                var zc = 0;
                short prev = 0;
                for (var i = 0; i < hop; i++)
                {
                    var sample = BitConverter.ToInt16(bytes, (offset + i) * 2);
                    energy += sample * sample;
                    if (i > 0 && Math.Sign(sample) != Math.Sign(prev) && sample != 0)
                    {
                        zc++;
                    }

                    prev = sample;
                }

                var rms = (uint)Math.Min(65535, Math.Sqrt(energy / (double)hop));
                points.Add((rms << 16) | (uint)zc);
            }

            return new AudioFingerprint { Points = points.ToArray(), SecondsPerPoint = hop / 8000.0 };
        }
        finally
        {
            if (File.Exists(temp))
            {
                File.Delete(temp);
            }
        }
    }

    private static AudioFingerprint? ParseFpcalc(string output, int analyzedSeconds)
    {
        uint[]? points = null;
        foreach (var line in output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (line.StartsWith("FINGERPRINT=", StringComparison.Ordinal))
            {
                points = line["FINGERPRINT=".Length..]
                    .Split(',', StringSplitOptions.RemoveEmptyEntries)
                    .Select(v => uint.TryParse(v, out var n) ? n : 0)
                    .ToArray();
            }
        }

        if (points is null || points.Length < 16)
        {
            return null;
        }

        var secondsPerPoint = analyzedSeconds / (double)points.Length;
        if (secondsPerPoint <= 0 || secondsPerPoint > 1)
        {
            secondsPerPoint = 0.128;
        }

        return new AudioFingerprint { Points = points, SecondsPerPoint = secondsPerPoint };
    }

    private static bool Close(uint left, uint right)
        => BitOperations.PopCount(left ^ right) <= 6;

    private static string? FindFfmpeg()
    {
        foreach (var candidate in new[]
                 {
                     "/usr/local/bin/ffmpeg-jellyfin-fast",
                     "/usr/lib/jellyfin-ffmpeg/ffmpeg",
                     FindExecutable("ffmpeg")
                 })
        {
            if (!string.IsNullOrEmpty(candidate) && File.Exists(candidate))
            {
                return candidate;
            }
        }

        return null;
    }

    private static string? FindExecutable(string name)
    {
        var paths = (Environment.GetEnvironmentVariable("PATH") ?? string.Empty).Split(Path.PathSeparator);
        foreach (var dir in paths.Concat(new[] { "/usr/bin", "/usr/local/bin" }))
        {
            var full = Path.Combine(dir, name);
            if (File.Exists(full))
            {
                return full;
            }
        }

        return null;
    }

    private static async Task<string> RunAsync(string fileName, string arguments, CancellationToken cancellationToken)
    {
        using var process = new Process
        {
            StartInfo = new ProcessStartInfo
            {
                FileName = fileName,
                Arguments = arguments,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false
            }
        };
        process.Start();
        var stdout = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var stderr = process.StandardError.ReadToEndAsync(cancellationToken);
        await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
        var output = await stdout.ConfigureAwait(false);
        if (process.ExitCode != 0 && string.IsNullOrWhiteSpace(output))
        {
            output = await stderr.ConfigureAwait(false);
        }

        return output;
    }
}
