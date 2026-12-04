using DrugExplorer.Domain.Exceptions;

namespace DrugExplorer.DrugCatalog.Service.Api;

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
            if (exception is not ArgumentException and not ExternalApiException and not SearchProcessingException)
            {
                logger.LogError(exception, "Unhandled Drug Catalog request failure");
            }

            var response = context.Response;
            response.ContentType = "application/json";
            var body = new ErrorResponse
            {
                Timestamp = DateTime.UtcNow,
                TraceId = context.TraceIdentifier
            };

            switch (exception)
            {
                case ExternalApiException external:
                    response.StatusCode = external.HttpStatusCode ?? StatusCodes.Status502BadGateway;
                    body.ErrorCode = "EXTERNAL_API_ERROR";
                    body.Message = external.Message;
                    body.Details = $"API: {external.ApiName}";
                    break;
                case SearchProcessingException search:
                    response.StatusCode = StatusCodes.Status400BadRequest;
                    body.ErrorCode = "SEARCH_PROCESSING_ERROR";
                    body.Message = search.Message;
                    body.Details = $"Step: {search.ProcessingStep}, Query: {search.Query}";
                    break;
                case ArgumentException argument:
                    response.StatusCode = StatusCodes.Status400BadRequest;
                    body.ErrorCode = "INVALID_ARGUMENT";
                    body.Message = argument.Message;
                    break;
                default:
                    response.StatusCode = StatusCodes.Status500InternalServerError;
                    body.ErrorCode = "INTERNAL_SERVER_ERROR";
                    body.Message = "An unexpected error occurred";
                    body.Details = exception.Message;
                    break;
            }

            await response.WriteAsJsonAsync(body);
        }
    }
}
