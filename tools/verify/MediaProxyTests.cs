using System;
using Aerial;

/// <summary>
/// Tests for the loopback proxy's url mapping and range parsing (MediaProxy.cs) and the Apple
/// host check (AppleTrust.cs). Offline: nothing here opens a socket.
/// </summary>
static class MediaProxyTests
{
    static int failures;

    static void Check(string label, Action body)
    {
        Console.Write("- " + label + " ... ");
        try
        {
            body();
            Console.WriteLine("ok");
        }
        catch (Exception ex)
        {
            Console.WriteLine("FAIL: " + ex.Message);
            failures++;
        }
    }

    static void Assert(bool cond, string msg)
    {
        if (!cond) throw new Exception(msg);
    }

    const string Token = "0123456789abcdef";
    const string Prefix = "http://127.0.0.1:5555/" + Token + "/";

    public static int Run()
    {
        Console.WriteLine();
        Console.WriteLine("MediaProxy:");

        Check("https urls round-trip through the loopback prefix", () =>
        {
            var source = new Uri("https://sylvan.apple.com/Aerials/2x/Videos/A_B%20C_SDR_2K_HEVC.mov?x=1");
            var wrapped = MediaProxy.Wrap(Prefix, source);
            Assert(wrapped != null, "not wrapped");
            Assert(wrapped.Scheme == "http" && wrapped.Host == "127.0.0.1" && wrapped.Port == 5555, "wrong endpoint: " + wrapped);
            Assert(wrapped.AbsolutePath.EndsWith(".mov"), "extension lost: " + wrapped);

            var back = MediaProxy.Unwrap(Token, wrapped.PathAndQuery);
            Assert(back != null, "not unwrapped");
            Assert(back.AbsoluteUri == source.AbsoluteUri, "round trip changed the url: " + back);
        });

        Check("non-default ports survive the round trip", () =>
        {
            var source = new Uri("https://example.com:8443/v.mp4");
            var back = MediaProxy.Unwrap(Token, MediaProxy.Wrap(Prefix, source).PathAndQuery);
            Assert(back != null && back.Port == 8443, "port lost");
        });

        Check("http, file and relative urls are not wrapped", () =>
        {
            Assert(MediaProxy.Wrap(Prefix, new Uri("http://example.com/v.mov")) == null, "http wrapped");
            Assert(MediaProxy.Wrap(Prefix, new Uri(@"C:\cache\v.mov")) == null, "file wrapped");
            Assert(MediaProxy.Wrap(null, new Uri("https://example.com/v.mov")) == null, "wrapped with no proxy");
        });

        Check("requests without the token, or smuggling a host, are refused", () =>
        {
            Assert(MediaProxy.Unwrap(Token, "/https/sylvan.apple.com/v.mov") == null, "no token accepted");
            Assert(MediaProxy.Unwrap(Token, "/wrongtoken/https/sylvan.apple.com/v.mov") == null, "wrong token accepted");
            Assert(MediaProxy.Unwrap(Token, "/" + Token + "/http/sylvan.apple.com/v.mov") == null, "http upstream accepted");
            Assert(MediaProxy.Unwrap(Token, "/" + Token + "/https//evil/v.mov") == null, "empty host accepted");
            Assert(MediaProxy.Unwrap(Token, "/" + Token + "/https/user:pw@evil.com/v.mov") == null, "userinfo accepted");
            Assert(MediaProxy.Unwrap(null, "/" + Token + "/https/sylvan.apple.com/v.mov") == null, "accepted before start");
        });

        Check("byte ranges are parsed", () =>
        {
            long from, to;
            Assert(MediaProxy.TryParseRange("bytes=0-", out from, out to) && from == 0 && to == -1, "open range");
            Assert(MediaProxy.TryParseRange("bytes=100-199", out from, out to) && from == 100 && to == 199, "closed range");
            Assert(MediaProxy.TryParseRange("bytes=-500", out from, out to) && from == -500, "suffix range");
            Assert(!MediaProxy.TryParseRange("bytes=0-1,5-6", out from, out to), "multi range accepted");
            Assert(!MediaProxy.TryParseRange("bytes=9-3", out from, out to), "backwards range accepted");
            Assert(!MediaProxy.TryParseRange("items=0-1", out from, out to), "other unit accepted");
            Assert(!MediaProxy.TryParseRange(null, out from, out to), "null accepted");
        });

        Check("only Apple hosts get the bundled-root exception", () =>
        {
            Assert(AppleTrust.IsAppleHost("sylvan.apple.com"), "sylvan");
            Assert(AppleTrust.IsAppleHost("SYLVAN.APPLE.COM."), "case / trailing dot");
            Assert(AppleTrust.IsAppleHost("sylvan.g.aaplimg.com"), "aaplimg");
            Assert(!AppleTrust.IsAppleHost("apple.com.evil.com"), "suffix trick");
            Assert(!AppleTrust.IsAppleHost("evilapple.com"), "no dot boundary");
            Assert(!AppleTrust.IsAppleHost(""), "empty");
        });

        return failures;
    }
}
