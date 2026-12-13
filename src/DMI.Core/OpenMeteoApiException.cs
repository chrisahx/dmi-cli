using System.Net;

namespace DMI.Core;

public sealed class OpenMeteoApiException(
    string message,
    HttpStatusCode? statusCode = null,
    Uri? requestUri = null,
    bool retryable = false,
    Exception? inner = null
) : Exception(message, inner)
{
    public HttpStatusCode? StatusCode { get; } = statusCode;
    public Uri? RequestUri { get; } = requestUri;
    public bool Retryable { get; } = retryable;
}
