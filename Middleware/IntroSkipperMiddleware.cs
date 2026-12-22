using System.Text;
using Microsoft.AspNetCore.Http;

namespace Jellyfin.Plugin.NativeIntroSkipper.Middleware;

/// <summary>
/// Injects the skip button script into Jellyfin Web HTML without editing files on disk.
/// </summary>
public sealed class IntroSkipperMiddleware
{
    private readonly RequestDelegate _next;

    public IntroSkipperMiddleware(RequestDelegate next)
    {
        _next = next;
    }

    public async Task InvokeAsync(HttpContext context)
    {
        var path = context.Request.Path.Value ?? string.Empty;
        var inject = path.StartsWith("/web", StringComparison.OrdinalIgnoreCase)
            && !path.Contains("ConfigurationPage", StringComparison.OrdinalIgnoreCase)
            && HttpMethods.IsGet(context.Request.Method);

        if (!inject)
        {
            await _next(context);
            return;
        }

        // Rewriting a gzip body leaves Jellyfin Web unreadable for browsers.
        context.Request.Headers.Remove("Accept-Encoding");

        var original = context.Response.Body;
        await using var buffer = new MemoryStream();
        context.Response.Body = buffer;
        try
        {
            await _next(context);
            buffer.Position = 0;
            var contentType = context.Response.ContentType ?? string.Empty;
            if (contentType.Contains("text/html", StringComparison.OrdinalIgnoreCase) && context.Response.StatusCode == 200)
            {
                var html = await new StreamReader(buffer, Encoding.UTF8).ReadToEndAsync();
                const string tag = "<script src=\"/NativeIntroSkipper/skip-button.js\" defer></script>";
                if (!html.Contains("/NativeIntroSkipper/skip-button.js", StringComparison.Ordinal))
                {
                    html = html.Contains("</body>", StringComparison.OrdinalIgnoreCase)
                        ? html.Replace("</body>", tag + "</body>", StringComparison.OrdinalIgnoreCase)
                        : html + tag;
                }

                var bytes = Encoding.UTF8.GetBytes(html);
                context.Response.Headers.Remove("Content-Encoding");
                context.Response.ContentLength = bytes.Length;
                context.Response.Body = original;
                await original.WriteAsync(bytes);
                return;
            }

            buffer.Position = 0;
            context.Response.Body = original;
            await buffer.CopyToAsync(original);
        }
        finally
        {
            context.Response.Body = original;
        }
    }
}
