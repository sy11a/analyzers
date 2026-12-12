using System.Net;
using Sy11a.Deps.Mirror;

namespace Sy11a.Deps.Tests;

/// <summary>
/// The plan's local HTTP stub: an <see cref="HttpMessageHandler"/> that answers each absolute URL from a route table and
/// records every request. A URL with no route answers 404. Nothing reaches the network.
/// </summary>
internal sealed class MirrorStub : HttpMessageHandler
{
    public const string ChannelBase = "https://builds.dotnet.microsoft.com/dotnet/release-metadata/";

    private readonly Dictionary<string, Func<HttpRequestMessage, HttpResponseMessage>> _routes = [with(StringComparer.Ordinal)];

    private readonly List<string> _requests = [];

    public static string Index => MirrorSources.ReleaseIndex.Uri.ToString();

    public static string Kev => MirrorSources.Kev.Uri.ToString();

    public static string Channel10 => ChannelBase + "10.0/releases.json";

    public static string Channel9 => ChannelBase + "9.0/releases.json";

    /// <summary>
    /// The URLs asked for, in order.
    /// </summary>
    public IReadOnlyList<string> Requests => _requests;

    /// <summary>
    /// The four frozen fixture files served under their real URLs.
    /// </summary>
    public static MirrorStub FullyServed()
    {
        MirrorStub stub = new();
        stub.Serve(Index, MirrorFixtures.Read("dotnet-releases-index.json"));
        stub.Serve(Channel10, MirrorFixtures.Read("dotnet-releases-10.0.json"));
        stub.Serve(Channel9, MirrorFixtures.Read("dotnet-releases-9.0.json"));
        stub.Serve(Kev, MirrorFixtures.Read("cisa-kev.json"));
        return stub;
    }

    public void Serve(string url, byte[] body)
        => Respond(url, _ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(body) });

    public void Fail(string url, HttpStatusCode status)
        => Respond(url, _ => new HttpResponseMessage(status));

    public void RedirectTo(string url, string location)
        => Respond(url, _ => Redirect(location));

    public void Respond(string url, Func<HttpRequestMessage, HttpResponseMessage> response)
        => _routes[url] = response;

    public int RequestCount(string url) => _requests.Count(request => string.Equals(request, url, StringComparison.Ordinal));

    public static HttpResponseMessage Redirect(string location)
    {
        HttpResponseMessage response = new(HttpStatusCode.Redirect);
        response.Headers.Location = new Uri(location, UriKind.RelativeOrAbsolute);
        return response;
    }

    /// <summary>
    /// A 200 whose body is the generated stream and which declares no length.
    /// </summary>
    public static HttpResponseMessage Streaming(GeneratedStream body)
        => new(HttpStatusCode.OK) { Content = new StreamContent(body) };

    /// <summary>
    /// A 200 that declares <paramref name="declaredLength"/> bytes and carries only <paramref name="body"/>.
    /// </summary>
    public static HttpResponseMessage Declaring(long declaredLength, byte[] body)
    {
        ByteArrayContent content = new(body);
        content.Headers.ContentLength = declaredLength;
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
    }

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        string url = request.RequestUri!.ToString();
        _requests.Add(url);
        return Task.FromResult(Answer(url, request));
    }

    private HttpResponseMessage Answer(string url, HttpRequestMessage request)
    {
        if (_routes.TryGetValue(url, out Func<HttpRequestMessage, HttpResponseMessage>? route))
        {
            return route(request);
        }

        return new HttpResponseMessage(HttpStatusCode.NotFound);
    }
}
