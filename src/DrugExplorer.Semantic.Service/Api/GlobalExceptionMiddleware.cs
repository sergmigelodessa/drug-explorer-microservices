using DrugExplorer.Domain.Exceptions;

namespace DrugExplorer.Semantic.Service.Api;

public sealed class GlobalExceptionMiddleware(
    RequestDelegate next,
    ILogger<GlobalExceptionMiddleware> logger)
{
    public async Task InvokeAsync(HttpContext context)
    {
        try
        {
            await next(context);
        }
        catch (Exception exception)
        {
            if (context.Response.HasStarted)
            {
                throw;
            }

            var (status, errorCode, message, details) = exception switch
            {
                ExternalApiException external => (external.HttpStatusCode ?? 502, "EXTERNAL_API_ERROR",
                    external.Message, $"API: {external.ApiName}"),
                SearchProcessingException search => (400, "SEARCH_PROCESSING_ERROR",
                    search.Message, $"Step: {search.ProcessingStep}, Query: {search.Query}"),
                ArgumentException argument => (400, "INVALID_ARGUMENT", argument.Message, (string?)null),
                _ => (500, "INTERNAL_SERVER_ERROR", "An unexpected error occurred", exception.Message)
            };
            if (status >= 500)
            {
                logger.LogError(exception, "Semantic service request failed");
            }

            context.Response.StatusCode = status;
            await context.Response.WriteAsJsonAsync(new
            {
                ErrorCode = errorCode,
                Message = message,
                Details = details,
                Timestamp = DateTime.UtcNow,
                TraceId = context.TraceIdentifier
            });
        }
    }
}
