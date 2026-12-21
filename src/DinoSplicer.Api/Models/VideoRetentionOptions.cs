using System.ComponentModel.DataAnnotations;

namespace DinoSplicer.Api.Models;

public class VideoRetentionOptions
{
    public const string SectionName = "VideoRetention";

    // How long uploaded video is kept
    [Range(1, 24 * 365)]
    public int RetentionHours { get; set; } = 48;

    // How often cleanup worker looks for expired video
    [Range(1, 24 * 60)]
    public int CleanupIntervalMinutes { get; set; } = 30;

    public TimeSpan RetentionPeriod => TimeSpan.FromHours(RetentionHours);

    public TimeSpan CleanupInterval => TimeSpan.FromMinutes(CleanupIntervalMinutes);
}
