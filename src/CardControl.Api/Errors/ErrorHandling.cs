using Microsoft.AspNetCore.Diagnostics;

namespace CardControl.Api.Errors;

public static class ErrorHandlingSetup
{
    /// <summary>Turns exceptions into Problem Details. Add <c>UseExceptionHandler()</c> first in the pipeline.</summary>
    public static IServiceCollection AddErrorHandling(this IServiceCollection services)
    {
        services.AddProblemDetails();
        // Handlers run in order: an expected failure first, then anything else.
        services.AddExceptionHandler<ApiExceptionHandler>();
        services.AddExceptionHandler<UnexpectedExceptionHandler>();
        return services;
    }
}

/// <summary>An expected failure: the status and code the code asked for.</summary>
public sealed class ApiExceptionHandler : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(HttpContext context, Exception exception, CancellationToken cancellationToken)
    {
        if (exception is not ApiException api)
            return false;

        await ProblemResults.Create(context, api.StatusCode, api.Code, api.Message, api.Detail).ExecuteAsync(context);
        return true;
    }
}

/// <summary>Anything else is a bug in this API: a generic 500 that says nothing about the cause.</summary>
public sealed class UnexpectedExceptionHandler(ILogger<UnexpectedExceptionHandler> logger) : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(HttpContext context, Exception exception, CancellationToken cancellationToken)
    {
        // The caller went away. There is nobody to answer.
        if (exception is OperationCanceledException && context.RequestAborted.IsCancellationRequested)
            return true;

        // The cause stays in the log and out of the response. Logged here because the framework doesn't log an
        // exception that a handler has handled. Nothing in this API puts a PAN into an exception.
        logger.LogError(exception, "Unhandled exception for {Method} {Path}", context.Request.Method, context.Request.Path);

        await ProblemResults
            .Create(context, StatusCodes.Status500InternalServerError, ErrorCodes.InternalError, "Internal error")
            .ExecuteAsync(context);
        return true;
    }
}
