using System.Text.Json;
using Microsoft.AspNetCore.Diagnostics;

namespace Tuisyen.Api;

/// <summary>
/// Unreadable request bodies (bad JSON, "4pm" for a time, "Funday" for a day) are the caller's
/// mistake: answer 400 with a short reason instead of a 500.
/// </summary>
public sealed class BadRequestHandler(IProblemDetailsService problems) : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(HttpContext httpContext, Exception exception, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(httpContext);
        if (exception is not BadHttpRequestException bad)
        {
            return false;
        }

        var reason = bad.InnerException is JsonException json
            ? $"The request body could not be read{(json.Path is { } path ? $" at {path}" : "")}. Check dates (2027-01-04), times (16:00) and days (Monday)."
            : bad.Message;

        httpContext.Response.StatusCode = bad.StatusCode;
        return await problems.TryWriteAsync(new ProblemDetailsContext
        {
            HttpContext = httpContext,
            Exception = exception,
            ProblemDetails = { Status = bad.StatusCode, Title = "Bad request", Detail = reason },
        });
    }
}
