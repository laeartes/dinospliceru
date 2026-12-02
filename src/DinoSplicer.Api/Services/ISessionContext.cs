namespace DinoSplicer.Api.Services;

/// <summary>Provides the anonymous session identifier associated with the current HTTP request.</summary>
public interface ISessionContext
{
    Guid SessionId { get; }
}
