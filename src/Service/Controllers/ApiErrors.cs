using Microsoft.AspNetCore.Mvc;

namespace VspcKastenPlugin.Controllers;

/// <summary>
/// The VSPC REST error body, <c>{"errors":[{"message","type","code"}]}</c>, the only error shape the UI
/// kit reads. The SDK REST conventions write it for exceptions and unreadable bodies; these helpers write
/// it for the answers a controller chooses. Same <c>type</c> and <c>code</c> as the SDK (seen in a test).
/// </summary>
public static class ApiErrors
{
    public sealed record Error(string Message, string Type, int Code);

    public sealed record Body(IReadOnlyList<Error> Errors);

    public static ObjectResult BadRequest(string message) => Result(StatusCodes.Status400BadRequest, message);

    public static ObjectResult NotFound(string message) => Result(StatusCodes.Status404NotFound, message);

    /// <summary>VSPC, which this service calls with the plugin API key, did not answer.</summary>
    public static ObjectResult BadGateway(string message) => Result(StatusCodes.Status502BadGateway, message);

    private static ObjectResult Result(int status, string message) =>
        new(new Body([new Error(message, "logical", status)])) { StatusCode = status };
}
