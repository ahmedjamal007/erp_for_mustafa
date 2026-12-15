using MedicalTrading.Application.Common.Exceptions;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using MySql.Data.MySqlClient;

namespace MedicalTrading.Api.Errors;

/// <summary>
/// Converts exceptions into RFC 7807 "problem details" responses so every client
/// (desktop, mobile, bot) receives errors in one predictable shape.
/// Unexpected errors are logged in full but only a generic message (+ trace id) is returned.
/// </summary>
internal sealed class AppExceptionHandler(IProblemDetailsService problemDetails, ILogger<AppExceptionHandler> logger)
    : IExceptionHandler
{
    private const int MySqlDuplicateEntry = 1062;
    private const int MySqlForeignKeyViolation = 1451;

    public async ValueTask<bool> TryHandleAsync(HttpContext httpContext, Exception exception, CancellationToken cancellationToken)
    {
        var (status, title, detail) = exception switch
        {
            ValidationException => (StatusCodes.Status400BadRequest, "Validation failed", exception.Message),
            AuthenticationFailedException => (StatusCodes.Status401Unauthorized, "Sign-in failed", exception.Message),
            ForbiddenException => (StatusCodes.Status403Forbidden, "Access denied", exception.Message),
            NotFoundException => (StatusCodes.Status404NotFound, "Not found", exception.Message),
            ConflictException => (StatusCodes.Status409Conflict, "Conflict", exception.Message),
            DbUpdateConcurrencyException => (StatusCodes.Status409Conflict, "Record changed by another user",
                "This record was modified by another user after you opened it. Reload it and apply your changes again."),
            DbUpdateException { InnerException: MySqlException { Number: MySqlDuplicateEntry } } =>
                (StatusCodes.Status409Conflict, "Duplicate value", "A record with the same unique value already exists."),
            DbUpdateException { InnerException: MySqlException { Number: MySqlForeignKeyViolation } } =>
                (StatusCodes.Status409Conflict, "Record in use", "This record is referenced by other data and cannot be removed."),
            BusinessRuleException => (StatusCodes.Status422UnprocessableEntity, "Business rule violated", exception.Message),
            BadHttpRequestException bad => (bad.StatusCode, "Bad request", bad.Message),
            _ => (StatusCodes.Status500InternalServerError, "Unexpected error",
                "An unexpected error occurred. The details were written to the server log."),
        };

        if (status >= 500)
            logger.LogError(exception, "Unhandled exception for {Method} {Path}", httpContext.Request.Method, httpContext.Request.Path);
        else
            logger.LogInformation("Request {Method} {Path} failed with {Status}: {Message}",
                httpContext.Request.Method, httpContext.Request.Path, status, exception.Message);

        ProblemDetails problem = exception is ValidationException validation
            ? new ValidationProblemDetails(validation.Errors) { Title = title, Detail = detail, Status = status }
            : new ProblemDetails { Title = title, Detail = detail, Status = status };

        httpContext.Response.StatusCode = status;
        return await problemDetails.TryWriteAsync(new ProblemDetailsContext
        {
            HttpContext = httpContext,
            ProblemDetails = problem,
            Exception = exception,
        });
    }
}
