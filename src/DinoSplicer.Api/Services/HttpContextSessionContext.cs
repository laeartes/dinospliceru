using DinoSplicer.Api.Middleware;

namespace DinoSplicer.Api.Services;

/// <summary>Reads the active session identifier stored in <see cref="HttpContext.Items"/> by <see cref="SessionCookieMiddleware"/>.</summary>
public class HttpContextSessionContext(IHttpContextAccessor httpContextAccessor) : ISessionContext
{
    public Guid SessionId
    {
        get
        {
            HttpContext? context = httpContextAccessor.HttpContext;
            if (context?.Items.TryGetValue(SessionCookieMiddleware.SessionIdItemKey, out object? value) == true
                && value is Guid sessionId)
            {
                return sessionId;
            }

            throw new InvalidOperationException("No active session ID is available for the current HTTP request.");
        }
    }
}
