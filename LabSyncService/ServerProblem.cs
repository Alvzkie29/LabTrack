using System.Net.Sockets;
using System.Security.Authentication;

namespace LabSyncService;

/// <summary>
/// Says in plain words why the Master PC could not sync with the Server, and what the lab staff
/// should check. Shown on the Master PC's status page.
/// </summary>
public static class ServerProblem
{
    public static string Describe(Exception error, string serverUrl)
    {
        var host = Uri.TryCreate(serverUrl, UriKind.Absolute, out var uri) ? uri.Host : serverUrl;
        if (NameNotFound(error))
            return $"This Master PC can't find the Server named \"{host}\". Check that both computers are on the same Wi-Fi or network.";
        if (Find<AuthenticationException>(error) is not null
            || error is HttpRequestException { HttpRequestError: HttpRequestError.SecureConnectionError })
            return $"The Server at {host} answered, but with a different security certificate than the one this Master PC was paired with. "
                + "Pair this Master PC again in LabTrack Setup with a new pairing file from the Server.";
        if (error is HttpRequestException { StatusCode: System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.Forbidden })
            return "The Server refused this Master PC's sync key. Pair this Master PC again in LabTrack Setup with a new pairing file from the Server.";
        if (error is HttpRequestException { StatusCode: { } status } && (int)status >= 500)
            return $"The Server at {host} had a problem and could not answer. It will be tried again in 30 seconds.";
        if (error is TaskCanceledException or OperationCanceledException)
            return $"The Server at {host} took too long to answer. The network may be slow, or the Server is busy.";
        if (error is InvalidDataException)
            return error.Message;
        return $"The Server at {host} is not answering, and this Master PC could not find it anywhere else on this network. "
            + "Check that the Server computer is on and connected to the same Wi-Fi or network. This Master PC keeps looking every 30 seconds.";
    }

    private static bool NameNotFound(Exception error) =>
        error is HttpRequestException { HttpRequestError: HttpRequestError.NameResolutionError }
        || Find<SocketException>(error) is { SocketErrorCode: SocketError.HostNotFound or SocketError.NoData or SocketError.TryAgain };

    private static T? Find<T>(Exception? error) where T : Exception
    {
        for (var e = error; e is not null; e = e.InnerException)
            if (e is T match) return match;
        return null;
    }
}
