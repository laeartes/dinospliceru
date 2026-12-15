namespace DinoSplicer.Api.Services;

public enum VideoDeletionResult
{
    Deleted,
    NotFound,
    InUse,
    VideoProcessing,
    Splicing,
    Cutting,
    Compressing
}
