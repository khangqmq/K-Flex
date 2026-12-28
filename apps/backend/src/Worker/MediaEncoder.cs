using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Netflix.Worker;

internal static class MediaEncoder
{
    private const string InputFormats = "mov,mp4,m4a,3gp,3g2,mj2,matroska,webm,avi,mpegts,mpeg";
    private static readonly (int Height, int Bitrate)[] Ladder = [(240, 400), (480, 1200), (720, 2500), (1080, 4800)];

    public static async Task<long> EncodeAsync(string directory, CancellationToken cancellation)
    {
        var probeOutput = await RunAsync("ffprobe", directory,
            ["-v", "fatal", "-max_alloc", "134217728", "-protocol_whitelist", "file", "-format_whitelist", InputFormats,
             "-max_streams", "16",
             "-show_entries", "format=duration:stream=index,codec_type,width,height:stream_disposition=attached_pic",
             "-of", "json", "source"], cancellation);
        using var probe = JsonDocument.Parse(probeOutput);
        var streams = probe.RootElement.GetProperty("streams");
        var video = streams.EnumerateArray().FirstOrDefault(stream =>
            stream.TryGetProperty("codec_type", out var codecType) && codecType.GetString() == "video" &&
            stream.GetProperty("disposition").GetProperty("attached_pic").GetInt32() == 0);
        if (video.ValueKind == JsonValueKind.Undefined ||
            video.GetProperty("width").GetInt32() is < 2 or > 8192 ||
            video.GetProperty("height").GetInt32() is < 2 or > 8192 ||
            !probe.RootElement.GetProperty("format").TryGetProperty("duration", out var durationValue) ||
            !double.TryParse(durationValue.GetString(), CultureInfo.InvariantCulture, out var duration) ||
            !double.IsFinite(duration) || duration is <= 0 or > 14400)
            throw new InvalidDataException("Unsupported media source dimensions or duration.");

        var audio = streams.EnumerateArray().FirstOrDefault(stream =>
            stream.TryGetProperty("codec_type", out var codecType) && codecType.GetString() == "audio");
        var videoIndex = video.GetProperty("index").GetInt32();
        var audioIndex = audio.ValueKind == JsonValueKind.Undefined ? (int?)null : audio.GetProperty("index").GetInt32();
        var height = Math.Min(1080, video.GetProperty("height").GetInt32()) / 2 * 2;
        var levels = Ladder.Where(level => level.Height < height).ToList();
        levels.Add((height, Ladder.First(level => level.Height >= height).Bitrate));

        var master = new StringBuilder("#EXTM3U\n#EXT-X-VERSION:3\n#EXT-X-INDEPENDENT-SEGMENTS\n");
        for (var index = 0; index < levels.Count; index++)
        {
            var level = levels[index];
            var variant = $"v{index}";
            var keyName = $"key{index}.bin";
            var keyInfo = $"key{index}.info";
            await File.WriteAllBytesAsync(Path.Combine(directory, keyName), RandomNumberGenerator.GetBytes(16), cancellation);
            await File.WriteAllTextAsync(Path.Combine(directory, keyInfo), $"{keyName}\n{keyName}\n", cancellation);
            var args = new List<string>
            {
                "-nostdin", "-hide_banner", "-v", "fatal", "-max_alloc", "134217728", "-filter_threads", "1",
                "-protocol_whitelist", "file,crypto", "-format_whitelist", InputFormats, "-max_streams", "16",
                "-threads", "2", "-i", "source",
                "-map", $"0:{videoIndex}", "-map_metadata", "-1", "-map_chapters", "-1", "-t", "14400",
                "-vf", $"scale=w='min(iw,1920)':h='min(ih,{level.Height})':force_original_aspect_ratio=decrease:force_divisible_by=2",
                "-r", "30", "-c:v", "libx264", "-threads:v", "2", "-preset", "veryfast", "-pix_fmt", "yuv420p",
                "-crf", "22", "-maxrate", $"{level.Bitrate}k", "-bufsize", $"{level.Bitrate * 2}k",
                "-force_key_frames", "expr:gte(t,n_forced*4)", "-sc_threshold", "0"
            };
            if (audioIndex is not null)
                args.AddRange(["-map", $"0:{audioIndex}", "-c:a", "aac", "-b:a", "128k", "-ac", "2", "-ar", "48000"]);

            args.AddRange(["-f", "hls", "-hls_time", "4", "-hls_playlist_type", "vod", "-hls_flags", "independent_segments",
                "-hls_key_info_file", keyInfo, "-hls_segment_filename", $"{variant}_%05d.ts", $"{variant}.m3u8"]);
            await RunAsync("ffmpeg", directory, args, cancellation);
            if (!File.Exists(Path.Combine(directory, $"{variant}_00000.ts")))
                throw new InvalidDataException("Media encode produced no segments.");

            master.Append(CultureInfo.InvariantCulture, $"#EXT-X-STREAM-INF:BANDWIDTH={(level.Bitrate + 160) * 1100}\n{variant}.m3u8\n");
        }

        await File.WriteAllTextAsync(Path.Combine(directory, "master.m3u8"), master.ToString(), cancellation);
        return Math.Max(1, (long)Math.Round(duration * 1000));
    }

    private static async Task<string> RunAsync(string program, string directory, IEnumerable<string> arguments,
        CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        var start = new ProcessStartInfo(program)
        {
            WorkingDirectory = directory,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        foreach (var argument in arguments)
            start.ArgumentList.Add(argument);

        using var process = Process.Start(start) ?? throw new IOException("Unable to start media encoder.");
        var output = process.StandardOutput.ReadToEndAsync();
        var drainErrors = process.StandardError.BaseStream.CopyToAsync(Stream.Null);
        try
        {
            await process.WaitForExitAsync(cancellation);
        }
        catch (OperationCanceledException)
        {
            if (!process.HasExited)
                process.Kill(entireProcessTree: true);
            await process.WaitForExitAsync();
            throw;
        }

        await drainErrors;
        if (process.ExitCode != 0)
            throw new InvalidDataException($"{program} rejected the media source.");
        return await output;
    }
}
