using DinoSplicer.Api.Models;

using Microsoft.Extensions.Options;

namespace DinoSplicer.Api.Middleware;

/// <summary>Issues and reads the anonymous <c>dino_session_id</c> HttpOnly cookie so each browser session is isolated.</summary>
public class SessionCookieMiddleware(RequestDelegate next, IWebHostEnvironment environment, IOptions<VideoRetentionOptions> retentionOptions)
{
    public const string CookieName = "dino_session_id";
    public const string SessionIdItemKey = "DinoSessionId";

    public Task InvokeAsync(HttpContext context)
    {
        if (!TryReadSessionId(context.Request, out Guid sessionId))
        {
            sessionId = Guid.NewGuid();
        }

        // Refresh the sliding 48h window on every request so newly uploaded videos stay reachable for their full retention period
        context.Response.Cookies.Append(CookieName, sessionId.ToString("D"), new CookieOptions
        {
            HttpOnly = true,
            SameSite = SameSiteMode.Lax,
            Secure = context.Request.IsHttps || !environment.IsDevelopment(),
            MaxAge = retentionOptions.Value.RetentionPeriod,
            Path = "/",
            IsEssential = true,
        });

        context.Items[SessionIdItemKey] = sessionId;
        return next(context);
    }

    private static bool TryReadSessionId(HttpRequest request, out Guid sessionId)
    {
        if (request.Cookies.TryGetValue(CookieName, out string? raw)
            && Guid.TryParse(raw, out Guid parsed)
            && parsed != Guid.Empty)
        {
            sessionId = parsed;
            return true;
        }

        sessionId = Guid.Empty;
        return false;
    }
}
