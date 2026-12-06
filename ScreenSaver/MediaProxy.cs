using System;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace Aerial
{
    /// <summary>
    /// A loopback http server that streams https videos to MediaElement.
    ///
    /// .NET Framework WPF cannot open https media (see VideoSurface.TryCreateMediaUri), and Apple's
    /// server no longer serves plain http - it redirects to https. So MediaElement is handed
    /// http://127.0.0.1:port/token/https/host/path and this class fetches the real https url with
    /// HttpWebRequest, where <see cref="AppleTrust"/> can vouch for Apple's certificate.
    ///
    /// Range requests are passed through, which is how the media pipeline seeks and finds the
    /// moov atom, so nothing is downloaded ahead of what the player asks for. Each connection
    /// serves one request and is closed. Only 127.0.0.1 is bound, so the firewall never asks,
    /// and the random token keeps other local programs from using it as an open proxy.
    /// </summary>
    internal static class MediaProxy
    {
        private const int MaxHeaderBytes = 16 * 1024;
        private const int CopyBufferBytes = 64 * 1024;
        private const int UpstreamTimeoutMs = 20000;
        private const int ClientTimeoutMs = 60000;

        private static readonly object Gate = new object();
        private static TcpListener listener;
        private static string prefix;   // http://127.0.0.1:port/token/
        private static string token;
        private static int failuresLogged;

        /// <summary>True once the listener is up; until then urls are left alone.</summary>
        public static bool IsRunning
        {
            get { lock (Gate) return prefix != null; }
        }

        /// <summary>Starts listening on a free loopback port. Safe to call more than once.</summary>
        public static bool Start()
        {
            lock (Gate)
            {
                if (prefix != null) return true;
                try
                {
                    var bytes = new byte[16];
                    using (var rng = RandomNumberGenerator.Create()) rng.GetBytes(bytes);
                    token = BitConverter.ToString(bytes).Replace("-", "").ToLowerInvariant();

                    listener = new TcpListener(IPAddress.Loopback, 0);
                    listener.Start();
                    var port = ((IPEndPoint)listener.LocalEndpoint).Port;
                    prefix = "http://127.0.0.1:" + port.ToString(CultureInfo.InvariantCulture) + "/" + token + "/";

                    var thread = new Thread(AcceptLoop) { IsBackground = true, Name = "MediaProxy" };
                    thread.Start(listener);
                    Log.Write("media proxy listening on 127.0.0.1:" + port.ToString(CultureInfo.InvariantCulture));
                    return true;
                }
                catch (Exception ex)
                {
                    Log.Write("media proxy could not start: " + Log.Describe(ex));
                    try { if (listener != null) listener.Stop(); } catch (Exception) { }
                    listener = null;
                    prefix = null;
                    return false;
                }
            }
        }

        /// <summary>
        /// Maps an https url to its loopback equivalent. Returns null when the proxy is not
        /// running or the url is not https.
        /// </summary>
        public static Uri Wrap(Uri source)
        {
            string current;
            lock (Gate) current = prefix;
            return Wrap(current, source);
        }

        internal static Uri Wrap(string proxyPrefix, Uri source)
        {
            if (proxyPrefix == null || source == null || !source.IsAbsoluteUri
                || source.Scheme != Uri.UriSchemeHttps)
                return null;

            var authority = source.IsDefaultPort
                ? source.Host
                : source.Host + ":" + source.Port.ToString(CultureInfo.InvariantCulture);
            // PathAndQuery is already escaped; the path keeps its file name and extension, which
            // the media pipeline uses to pick a demuxer.
            return new Uri(proxyPrefix + "https/" + authority + source.PathAndQuery);
        }

        /// <summary>Reverses <see cref="Wrap(string, Uri)"/> for a request target such as "/token/https/host/path".</summary>
        internal static Uri Unwrap(string expectedToken, string target)
        {
            if (string.IsNullOrEmpty(target) || expectedToken == null) return null;

            var head = "/" + expectedToken + "/https/";
            if (!target.StartsWith(head, StringComparison.Ordinal)) return null;

            var rest = target.Substring(head.Length);
            if (rest.Length == 0 || rest[0] == '/') return null;

            Uri upstream;
            if (!Uri.TryCreate("https://" + rest, UriKind.Absolute, out upstream)) return null;
            if (upstream.Scheme != Uri.UriSchemeHttps || upstream.UserInfo.Length > 0) return null;
            return upstream;
        }

        /// <summary>
        /// Parses a single-range "bytes=" header. Returns false for anything else (multiple
        /// ranges, other units), in which case the whole resource is requested.
        /// </summary>
        internal static bool TryParseRange(string header, out long from, out long to)
        {
            from = -1;
            to = -1;
            if (string.IsNullOrEmpty(header)) return false;

            header = header.Trim();
            if (!header.StartsWith("bytes=", StringComparison.OrdinalIgnoreCase)) return false;
            var spec = header.Substring(6).Trim();
            if (spec.IndexOf(',') >= 0) return false;

            var dash = spec.IndexOf('-');
            if (dash < 0) return false;
            var left = spec.Substring(0, dash).Trim();
            var right = spec.Substring(dash + 1).Trim();

            if (left.Length == 0)
            {
                // Suffix range: the last N bytes.
                long suffix;
                if (!long.TryParse(right, NumberStyles.None, CultureInfo.InvariantCulture, out suffix) || suffix <= 0)
                    return false;
                from = -suffix;
                return true;
            }

            if (!long.TryParse(left, NumberStyles.None, CultureInfo.InvariantCulture, out from)) return false;
            if (right.Length == 0) return true;
            if (!long.TryParse(right, NumberStyles.None, CultureInfo.InvariantCulture, out to) || to < from)
            {
                from = -1;
                to = -1;
                return false;
            }
            return true;
        }

        private static void AcceptLoop(object state)
        {
            var server = (TcpListener)state;
            while (true)
            {
                TcpClient client;
                try
                {
                    client = server.AcceptTcpClient();
                }
                catch (ObjectDisposedException) { return; }
                catch (SocketException) { return; }
                catch (InvalidOperationException) { return; }

                ThreadPool.QueueUserWorkItem(Serve, client);
            }
        }

        private static void Serve(object state)
        {
            using (var client = (TcpClient)state)
            {
                try
                {
                    client.NoDelay = true;
                    client.ReceiveTimeout = ClientTimeoutMs;
                    client.SendTimeout = ClientTimeoutMs;
                    var stream = client.GetStream();

                    string method, target, range;
                    if (!ReadRequest(stream, out method, out target, out range))
                    {
                        WriteStatus(stream, 400, "Bad Request");
                        return;
                    }

                    string currentToken;
                    lock (Gate) currentToken = token;
                    var upstream = Unwrap(currentToken, target);
                    if (upstream == null)
                    {
                        WriteStatus(stream, 404, "Not Found");
                        return;
                    }
                    if (method != "GET" && method != "HEAD")
                    {
                        WriteStatus(stream, 405, "Method Not Allowed");
                        return;
                    }

                    Forward(stream, method, upstream, range);
                }
                catch (IOException) { }            // the player closed the connection - routine
                catch (ObjectDisposedException) { }
                catch (Exception ex)
                {
                    Log.Write("media proxy: " + Log.Describe(ex));
                }
            }
        }

        private static void Forward(Stream client, string method, Uri upstream, string range)
        {
            var request = (HttpWebRequest)WebRequest.Create(upstream);
            request.Method = method;
            request.Timeout = UpstreamTimeoutMs;
            request.ReadWriteTimeout = UpstreamTimeoutMs;
            request.AllowAutoRedirect = true;
            request.AutomaticDecompression = DecompressionMethods.None;
            request.UserAgent = "Aerial";

            long from, to;
            if (TryParseRange(range, out from, out to))
            {
                if (to >= 0) request.AddRange(from, to);
                else request.AddRange(from);
            }

            HttpWebResponse response;
            try
            {
                response = (HttpWebResponse)request.GetResponse();
            }
            catch (WebException ex)
            {
                response = ex.Response as HttpWebResponse;
                if (response == null)
                {
                    LogUpstreamFailure(upstream, ex);
                    WriteStatus(client, 502, "Bad Gateway");
                    return;
                }
            }

            var complete = false;
            try
            {
                var code = (int)response.StatusCode;
                if (code >= 400) LogUpstreamFailure(upstream, "HTTP " + code.ToString(CultureInfo.InvariantCulture));
                else Interlocked.Exchange(ref failuresLogged, 0);

                var head = new StringBuilder();
                head.Append("HTTP/1.1 ").Append(code.ToString(CultureInfo.InvariantCulture)).Append(' ')
                    .Append(string.IsNullOrEmpty(response.StatusDescription) ? "OK" : response.StatusDescription)
                    .Append("\r\n");
                CopyHeader(head, response, "Content-Type");
                CopyHeader(head, response, "Content-Range");
                CopyHeader(head, response, "Last-Modified");
                CopyHeader(head, response, "ETag");
                if (response.ContentLength >= 0)
                    head.Append("Content-Length: ").Append(response.ContentLength.ToString(CultureInfo.InvariantCulture)).Append("\r\n");
                head.Append("Accept-Ranges: bytes\r\n");
                head.Append("Connection: close\r\n\r\n");

                var headBytes = Encoding.ASCII.GetBytes(head.ToString());
                client.Write(headBytes, 0, headBytes.Length);

                if (method != "HEAD")
                {
                    using (var body = response.GetResponseStream())
                    {
                        var buffer = new byte[CopyBufferBytes];
                        int read;
                        while ((read = body.Read(buffer, 0, buffer.Length)) > 0)
                            client.Write(buffer, 0, read);
                    }
                }
                complete = true;
            }
            finally
            {
                // The player routinely hangs up mid-body after a seek. Abort rather than let
                // Close() try to drain the rest of a large file; a finished response keeps its
                // connection for reuse.
                if (!complete) request.Abort();
                response.Close();
            }
        }

        /// <summary>
        /// Logs the first few upstream failures in a row, then stays quiet until something
        /// succeeds, so an outage doesn't write a line for every range request.
        /// </summary>
        private static void LogUpstreamFailure(Uri upstream, object reason)
        {
            if (Interlocked.Increment(ref failuresLogged) > 5) return;
            var ex = reason as Exception;
            Log.Write("media proxy: " + upstream.Host + upstream.AbsolutePath + " failed - "
                      + (ex != null ? Log.Describe(ex) : Convert.ToString(reason, CultureInfo.InvariantCulture)));
        }

        private static void CopyHeader(StringBuilder head, HttpWebResponse response, string name)
        {
            var value = response.Headers[name];
            if (!string.IsNullOrEmpty(value))
                head.Append(name).Append(": ").Append(value.Replace("\r", "").Replace("\n", "")).Append("\r\n");
        }

        private static void WriteStatus(Stream client, int code, string text)
        {
            var bytes = Encoding.ASCII.GetBytes("HTTP/1.1 " + code.ToString(CultureInfo.InvariantCulture) + " " + text
                                                + "\r\nContent-Length: 0\r\nConnection: close\r\n\r\n");
            client.Write(bytes, 0, bytes.Length);
        }

        /// <summary>Reads the request line and headers, keeping only what is forwarded.</summary>
        private static bool ReadRequest(Stream stream, out string method, out string target, out string range)
        {
            method = null;
            target = null;
            range = null;

            var buffer = new MemoryStream();
            int matched = 0;   // progress through "\r\n\r\n"
            while (matched < 4)
            {
                var b = stream.ReadByte();
                if (b < 0) return false;
                buffer.WriteByte((byte)b);
                if (buffer.Length > MaxHeaderBytes) return false;

                if (b == (matched % 2 == 0 ? '\r' : '\n')) matched++;
                else matched = b == '\r' ? 1 : 0;
            }

            var lines = Encoding.ASCII.GetString(buffer.ToArray()).Split(new[] { "\r\n" }, StringSplitOptions.None);
            var parts = lines[0].Split(' ');
            if (parts.Length != 3 || !parts[2].StartsWith("HTTP/1.", StringComparison.Ordinal)) return false;
            method = parts[0];
            target = parts[1];

            for (int i = 1; i < lines.Length; i++)
            {
                var colon = lines[i].IndexOf(':');
                if (colon <= 0) continue;
                if (string.Equals(lines[i].Substring(0, colon).Trim(), "Range", StringComparison.OrdinalIgnoreCase))
                    range = lines[i].Substring(colon + 1).Trim();
            }
            return true;
        }
    }
}
