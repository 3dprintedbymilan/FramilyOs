using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Mvc;
using Npgsql;

namespace Framily.Api.Shared.Web;

public sealed class InvalidInputExceptionHandler(IProblemDetailsService problems, ILogger<InvalidInputExceptionHandler> logger) : IExceptionHandler
{
    private static readonly HashSet<string> ClientInputStates =
    [
        PostgresErrorCodes.CharacterNotInRepertoire,
        PostgresErrorCodes.UntranslatableCharacter,
        PostgresErrorCodes.StringDataRightTruncation,
        PostgresErrorCodes.NumericValueOutOfRange,
        PostgresErrorCodes.DatetimeFieldOverflow,
        PostgresErrorCodes.InvalidDatetimeFormat,
        PostgresErrorCodes.InvalidTextRepresentation,
    ];

    public async ValueTask<bool> TryHandleAsync(HttpContext httpContext, Exception exception, CancellationToken cancellationToken)
    {
        var postgres = FindPostgres(exception);
        if (postgres is null || !ClientInputStates.Contains(postgres.SqlState))
        {
            return false;
        }

        logger.LogWarning("Rejected a request because the database refused its input (SQLSTATE {SqlState})", postgres.SqlState);
        httpContext.Response.StatusCode = StatusCodes.Status400BadRequest;
        return await problems.TryWriteAsync(new ProblemDetailsContext
        {
            HttpContext = httpContext,
            ProblemDetails = new ProblemDetails
            {
                Status = StatusCodes.Status400BadRequest,
                Title = "invalid_input",
                Detail = "The request contains a value that cannot be stored, such as a NUL character.",
                Extensions = { ["code"] = "invalid_input" },
            },
        });
    }

    private static PostgresException? FindPostgres(Exception? exception)
    {
        for (var current = exception; current is not null; current = current.InnerException)
        {
            if (current is PostgresException postgres)
            {
                return postgres;
            }
        }

        return null;
    }
}
