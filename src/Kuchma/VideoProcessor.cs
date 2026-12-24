using System.Diagnostics;
using System.Globalization;
using SkiaSharp;

namespace Kuchma;

internal static class VideoProcessor
{
    // Only accept local video containers. Never follow playlists or network URLs.
    private static readonly string[] InputOptions =
    [
        "-v", "quiet", "-protocol_whitelist", "file",
        "-format_whitelist", "mov,mp4,m4a,3gp,3g2,mj2,matroska,webm,avi",
        "-max_alloc", "134217728", "-max_pixels", "16777216", "-threads", "1"
    ];

    public static async Task<VideoFingerprint> ExtractAsync(
        string inputPath, string previewPath, VideoSettings settings, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(90));
        var token = timeout.Token;
        var folder = Directory.CreateTempSubdirectory("kuchma-frames-");
        try
        {
            var input = Path.GetFullPath(inputPath);
            var duration = await ProbeAsync(input, settings, token);
            var files = new List<string>();
            var frames = new List<VideoFrame>();
            for (int i = 0; i < settings.SampleFrames; i++)
            {
                // Seek to the middle of each interval before decoding, even for long clips.
                var position = (duration * (i + 0.5) / settings.SampleFrames).ToString("F6", CultureInfo.InvariantCulture);
                var file = Path.Combine(folder.FullName, $"{i}.png");
                await RunAsync(settings.FfmpegPath, token, "-nostdin", "-ss", position, "-i", input,
                    "-map", "0:V:0", "-an", "-sn", "-dn", "-frames:v", "1", "-threads", "1",
                    "-vf", "scale='min(512,iw)':'min(512,ih)':force_original_aspect_ratio=decrease", file);
                // A seek past the last video frame can succeed without producing a file.
                if (!File.Exists(file)) continue;
                var hash = ImageMatcher.Compute(file);
                frames.Add(new VideoFrame(hash.Pdq, hash.Quality));
                files.Add(file);
            }
            if (frames.Count == 0) throw new InvalidDataException("No decodable video frames.");
            token.ThrowIfCancellationRequested();
            WritePreview(files, previewPath);
            return new VideoFingerprint(duration, frames.ToArray());
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new InvalidDataException("Video processing timed out.");
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    private static async Task<double> ProbeAsync(string path, VideoSettings settings, CancellationToken ct)
    {
        var output = await RunAsync(settings.FfprobePath, ct, "-select_streams", "V:0",
            "-show_entries", "stream=width,height,duration:format=duration",
            "-of", "default=noprint_wrappers=1:nokey=1", "-i", path);
        var fields = output.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (fields.Length != 4 || !int.TryParse(fields[0], out var width) || !int.TryParse(fields[1], out var height)
            || width <= 0 || height <= 0 || (long)width * height > 16_777_216)
            throw new InvalidDataException("Missing or unsupported video stream.");

        static double Seconds(string value) =>
            double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var n)
            && double.IsFinite(n) && n > 0 ? n : 0;

        // Some containers (e.g. WebM) only expose the duration at the file level.
        double stream = Seconds(fields[2]), container = Seconds(fields[3]);
        if (Math.Max(stream, container) > settings.MaxDurationSeconds)
            throw new InvalidDataException("Video exceeds the duration limit.");
        if (stream == 0 && container == 0) throw new InvalidDataException("Unknown video duration.");
        return stream > 0 ? stream : container;
    }

    private static void WritePreview(List<string> files, string path)
    {
        const int tile = 320;
        int count = Math.Min(files.Count, 6), columns = count > 4 ? 3 : Math.Min(2, count);
        using var sheet = new SKBitmap(columns * tile, (count + columns - 1) / columns * tile);
        using var canvas = new SKCanvas(sheet);
        canvas.Clear(SKColors.Black);
        for (int i = 0; i < count; i++)
        {
            int index = i * (files.Count - 1) / Math.Max(1, count - 1);
            using var image = SKImage.FromEncodedData(files[index]) ?? throw new InvalidDataException("Invalid video frame.");
            float scale = Math.Min(1f, (float)tile / Math.Max(image.Width, image.Height));
            float w = image.Width * scale, h = image.Height * scale;
            var rect = SKRect.Create(i % columns * tile + (tile - w) / 2, i / columns * tile + (tile - h) / 2, w, h);
            canvas.DrawImage(image, rect, new SKSamplingOptions(SKFilterMode.Linear), null);
        }
        using var jpeg = sheet.Encode(SKEncodedImageFormat.Jpeg, 88) ?? throw new InvalidDataException("Invalid video preview.");
        using var output = File.Create(path);
        jpeg.SaveTo(output);
    }

    private static async Task<string> RunAsync(string tool, CancellationToken ct, params string[] arguments)
    {
        ct.ThrowIfCancellationRequested();
        var start = new ProcessStartInfo(tool)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true
        };
        foreach (var arg in InputOptions) start.ArgumentList.Add(arg);
        foreach (var arg in arguments) start.ArgumentList.Add(arg);
        using var process = Process.Start(start) ?? throw new IOException("Could not start the video tool.");
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.BaseStream.CopyToAsync(Stream.Null);
        try
        {
            await process.WaitForExitAsync(ct);
        }
        catch (OperationCanceledException)
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
            await process.WaitForExitAsync();
            throw;
        }
        await stderr;
        var output = await stdout;
        if (process.ExitCode != 0) throw new InvalidDataException("Cannot decode the video.");
        return output;
    }
}
