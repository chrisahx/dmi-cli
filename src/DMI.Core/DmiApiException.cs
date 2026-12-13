using System.Net;

namespace DMI.Core;

public sealed class DmiApiException : Exception
{
    public HttpStatusCode? StatusCode { get; }
    public Uri? RequestUri { get; }
    public bool Retryable { get; }

    public DmiApiException(
        string message,
        HttpStatusCode? statusCode = null,
        Uri? requestUri = null,
        bool retryable = false,
        Exception? inner = null
    )
        : base(message, inner)
    {
        StatusCode = statusCode;
        RequestUri = requestUri;
        Retryable = retryable;
    }
}
