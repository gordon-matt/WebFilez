using FFMpegCore;
using Microsoft.Extensions.Logging;
using WebFilez.Plugins.Video.Ffmpeg;
using WebFilez.Services.FileSystem;
using WebFilez.Services.Images;
using WebFilez.Services.Storage;

namespace WebFilez.Plugins.Video;

/// <summary>
/// Grabs one frame from the middle of a video. The bytes are a JPEG so the normal thumbnail
/// pipeline can scale them to WebP and cache them with the image thumbnails.
/// </summary>
internal sealed class VideoThumbnailSource(ILogger<VideoThumbnailSource> logger) : IThumbnailSource
{
    private const int MaxConcurrentCaptures = 2;

    /// <summary>
    /// Largest size the thumbnail cache stores. Smaller requests are fitted from this frame,
    /// so ffmpeg does not write a full-resolution image. Keep it in step with the sizes in
    /// <c>ThumbnailService</c>.
    /// </summary>
    private const int CaptureSize = 512;

    private static readonly TimeSpan CaptureTimeout = TimeSpan.FromSeconds(15);
    private static readonly SemaphoreSlim Gate = new(MaxConcurrentCaptures, MaxConcurrentCaptures);

    private static readonly HashSet<string> Extensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mp4", ".mpeg", ".mpg", ".mkv", ".m4v", ".avi", ".mov", ".webm", ".wmv"
    };

    public bool Supports(string fileName) =>
        FfmpegBootstrap.IsAvailable && Extensions.Contains(Path.GetExtension(fileName));

    public async Task<byte[]?> TryReadImageAsync(ResolvedPath target, CancellationToken cancellationToken = default)
    {
        if (!Supports(Path.GetFileName(target.VirtualPath)))
        {
            return null;
        }

        string? ownedFile = null;
        try
        {
            string videoPath = LocalVideoPath(target);
            if (videoPath.Length == 0)
            {
                ownedFile = TempVideoPath(target);
                await CopyToTempAsync(target, ownedFile, cancellationToken);
                videoPath = ownedFile;
            }

            return await CaptureJpegAsync(videoPath, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.LogDebug(ex, "Could not read a frame from {Path}", target.VirtualPath);
            return null;
        }
        finally
        {
            if (ownedFile is not null)
            {
                TryDelete(ownedFile);
            }
        }
    }

    /// <summary>
    /// A file-system root is already a local path. Any other provider's address is a key, not a file,
    /// so the bytes are copied before ffmpeg sees them.
    /// </summary>
    private static string LocalVideoPath(ResolvedPath target) =>
        FileSystemStorageProvider.IsFileSystem(target.Root.Provider) && File.Exists(target.PhysicalPath)
            ? target.PhysicalPath
            : string.Empty;

    private static string TempVideoPath(ResolvedPath target)
    {
        string extension = Path.GetExtension(target.VirtualPath);
        return Path.Combine(Path.GetTempPath(), "webfilez-" + Guid.NewGuid().ToString("N") + extension);
    }

    private static async Task CopyToTempAsync(ResolvedPath target, string path, CancellationToken cancellationToken)
    {
        await using var input = await target.Storage.OpenReadAsync(target.Location, cancellationToken);
        await using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        await input.CopyToAsync(output, cancellationToken);
    }

    private static async Task<byte[]?> CaptureJpegAsync(string videoPath, CancellationToken cancellationToken)
    {
        string framePath = Path.Combine(Path.GetTempPath(), "webfilez-" + Guid.NewGuid().ToString("N") + ".jpg");
        await Gate.WaitAsync(cancellationToken);
        try
        {
            var at = await GetMidpointAsync(videoPath, cancellationToken);
            bool captured = await TryCaptureAsync(videoPath, framePath, at, cancellationToken)
                || (at > TimeSpan.Zero && await TryCaptureAsync(videoPath, framePath, TimeSpan.Zero, cancellationToken));
            return !captured ? null : await File.ReadAllBytesAsync(framePath, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            return null;
        }
        finally
        {
            Gate.Release();
            TryDelete(framePath);
        }
    }

    private static async Task<TimeSpan> GetMidpointAsync(string videoPath, CancellationToken cancellationToken)
    {
        // Duration is the longest of the container and its streams, so a missing container duration still yields a midpoint.
        var media = await FFProbe.AnalyseAsync(videoPath, cancellationToken: cancellationToken);
        var duration = media.Duration;
        return duration > TimeSpan.Zero
            ? TimeSpan.FromTicks(duration.Ticks / 2)
            : TimeSpan.Zero;
    }

    private static async Task<bool> TryCaptureAsync(
        string videoPath,
        string outputPath,
        TimeSpan at,
        CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(CaptureTimeout);
        try
        {
            // Kill ffmpeg as soon as the capture is cancelled. The library otherwise waits five seconds.
            await BuildCapture(videoPath, outputPath, at)
                .CancellableThrough(timeout.Token, TimeSpan.Zero)
                .ProcessAsynchronously();
            return File.Exists(outputPath) && new FileInfo(outputPath).Length > 0;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return false;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return false;
        }
    }

    /// <summary>
    /// Seeking on the input stops at the nearest keyframe, so ffmpeg does not decode up to the exact time.
    /// The scale filter caps the frame at <see cref="CaptureSize"/> and keeps it inside that box.
    /// <c>protocol_whitelist</c> keeps ffmpeg on local files.
    /// </summary>
    internal static string BuildCaptureArguments(string videoPath, string outputPath, TimeSpan at) =>
        BuildCapture(videoPath, outputPath, at).Arguments;

    private static FFMpegArgumentProcessor BuildCapture(string videoPath, string outputPath, TimeSpan at)
    {
        string scale = $"{CaptureSize}:{CaptureSize}:force_original_aspect_ratio=decrease";
        return FFMpegArguments
            .FromFileInput(videoPath, options => options
                .WithCustomArgument("-nostdin")
                .WithCustomArgument("-protocol_whitelist file")
                .WithStartTime(at))
            .OutputToFile(outputPath, options => options
                .DisableAudio()
                .WithFrameCount(1)
                .WithVideoFilters(filters => filters.WithCustomFilter("scale", scale))
                .WithVideoQualityScale(5));
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (IOException)
        {
        }
    }
}