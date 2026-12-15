namespace MedicalTrading.Application.Common.Exceptions;

/// <summary>
/// Expected failures that carry a user-facing message. The API turns each type into the
/// matching HTTP status (see the API's ExceptionHandler); anything else becomes a 500.
/// </summary>
public abstract class AppException(string message) : Exception(message);

/// <summary>400: the input is invalid. <see cref="Errors"/> maps field name to messages.</summary>
public sealed class ValidationException(IDictionary<string, string[]> errors)
    : AppException("One or more validation errors occurred.")
{
    public IDictionary<string, string[]> Errors { get; } = errors;

    public ValidationException(string field, string error)
        : this(new Dictionary<string, string[]> { [field] = [error] }) { }
}

/// <summary>401: sign-in failed.</summary>
public sealed class AuthenticationFailedException(string message = "Invalid user name or password.")
    : AppException(message);

/// <summary>403: signed in, but not allowed.</summary>
public sealed class ForbiddenException(string message = "You do not have permission to perform this operation.")
    : AppException(message);

/// <summary>404: the record does not exist (or was deleted).</summary>
public sealed class NotFoundException(string entity, object key)
    : AppException($"{entity} '{key}' was not found.");

/// <summary>409: the record was changed by someone else, or a uniqueness rule failed.</summary>
public sealed class ConflictException(string message) : AppException(message);

/// <summary>422: the request is well-formed but breaks a business rule (e.g. insufficient stock).</summary>
public sealed class BusinessRuleException(string message) : AppException(message);
