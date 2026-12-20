using Jellyfin.Database.Implementations.Enums;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.MediaSegments;
using MediaBrowser.Model;
using MediaBrowser.Model.MediaSegments;

namespace Jellyfin.Plugin.NativeIntroSkipper.Services;

/// <summary>
/// Publishes detected intros through Jellyfin Media Segments so official apps can show Skip Intro.
/// </summary>
public sealed class IntroSegmentProvider : IMediaSegmentProvider
{
    private readonly IntroStorageService _storage;

    public IntroSegmentProvider(IntroStorageService storage)
    {
        _storage = storage;
    }

    public string Name => "Native Intro Skipper";

    public Task<IReadOnlyList<MediaSegmentDto>> GetMediaSegments(MediaSegmentGenerationRequest request, CancellationToken cancellationToken)
    {
        var record = _storage.Get(request.ItemId);
        if (record?.IntroStartSeconds is not double start || record.IntroEndSeconds is not double end || end <= start)
        {
            return Task.FromResult<IReadOnlyList<MediaSegmentDto>>(Array.Empty<MediaSegmentDto>());
        }

        IReadOnlyList<MediaSegmentDto> segments = new[]
        {
            new MediaSegmentDto
            {
                Id = record.EpisodeId,
                ItemId = record.EpisodeId,
                Type = MediaSegmentType.Intro,
                StartTicks = (long)(start * TimeSpan.TicksPerSecond),
                EndTicks = (long)(end * TimeSpan.TicksPerSecond)
            }
        };
        return Task.FromResult(segments);
    }

    public ValueTask<bool> Supports(BaseItem item)
        => ValueTask.FromResult(item is Episode);

    public Task CleanupExtractedData(Guid itemId, CancellationToken cancellationToken)
        => Task.CompletedTask;
}
