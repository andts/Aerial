using System;
using System.Net;
using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Threading;

namespace Aerial
{
    /// <summary>
    /// Lets https requests to Apple's video servers succeed on Windows.
    ///
    /// sylvan.apple.com presents a certificate issued by Apple's own "Apple Root CA", which is not
    /// in Microsoft's trusted root program, so Windows rejects the connection with
    /// SEC_E_UNTRUSTED_ROOT. Plain http used to work around that, but since early December 2026
    /// the server answers every http request with a 302 to https, so nothing streams at all.
    ///
    /// The fix is narrow: a certificate is accepted when Windows already trusts it, or when the
    /// host is an Apple one AND the chain builds to the exact Apple Root CA bundled below
    /// (compared byte for byte), the certificate is valid for server authentication, and nothing
    /// but the untrusted-root error remains. Name mismatches are never accepted. The system trust
    /// store is not touched.
    /// </summary>
    internal static class AppleTrust
    {
        /// <summary>
        /// Apple Root CA, from https://www.apple.com/appleca/AppleIncRootCertificate.cer.
        /// SHA-256 B0:B1:73:0E:CB:C7:FF:45:05:14:2C:49:F1:29:5E:6E:DA:6B:CA:ED:7E:2C:68:C5:BE:91:B5:A1:10:01:F0:24,
        /// valid until 2035-02-09.
        /// </summary>
        private const string AppleRootCaDer =
            "MIIEuzCCA6OgAwIBAgIBAjANBgkqhkiG9w0BAQUFADBiMQswCQYDVQQGEwJVUzETMBEGA1UEChMKQXBwbGUgSW5jLjEmMCQGA1UECxMdQXBwbGUgQ2VydGlmaWNhdGlvbiBBdXRob3JpdHkxFjAUBgNVBAMTDUFwcGxlIFJvb3QgQ0EwHhcNMDYwNDI1MjE0MDM2WhcNMzUwMjA5MjE0MDM2WjBiMQswCQYDVQQGEwJVUzETMBEGA1UEChMKQXBwbGUgSW5jLjEmMCQGA1UECxMdQXBwbGUgQ2VydGlmaWNhdGlvbiBBdXRob3JpdHkxFjAUBgNVBAMTDUFwcGxlIFJvb3QgQ0EwggEiMA0GCSqGSIb3DQEBAQUAA4IBDwAwggEKAoIBAQDkkakJH5HbHkdQ6wXtXnmELes2oldMVeyLGYne+Uts9QerIjAC6Bg++FAJ039BqJj50cpmnCRrEdCju+QbKsMflZ56DKRHi1vUFjczy8QPTc4UadHJGXL1XQ7Vf1+b8iUDulWPTV0N8WQ1IxVLFVkds5T39pyez1C6wVhQZ48ItCD3y6wsIG9wtj8BMIy3Q88PnT3zK0koGsj+zrW5DtleHNbLPbU6rfQPDgCSC7EhFi501TwN22IWq6NxkkdTVcGvL0Gz+PvjcM3mo0xFfh9Ma1CWQYnEdGILEINBhzOKgbEwWOxaBDKMaLOPHd5lc/9nXmW8Sdh2nzMUZaF3lMktAgMBAAGjggF6MIIBdjAOBgNVHQ8BAf8EBAMCAQYwDwYDVR0TAQH/BAUwAwEB/zAdBgNVHQ4EFgQUK9BpR5R2Cf70a40uQKb3R01/CF4wHwYDVR0jBBgwFoAUK9BpR5R2Cf70a40uQKb3R01/CF4wggERBgNVHSAEggEIMIIBBDCCAQAGCSqGSIb3Y2QFATCB8jAqBggrBgEFBQcCARYeaHR0cHM6Ly93d3cuYXBwbGUuY29tL2FwcGxlY2EvMIHDBggrBgEFBQcCAjCBthqBs1JlbGlhbmNlIG9uIHRoaXMgY2VydGlmaWNhdGUgYnkgYW55IHBhcnR5IGFzc3VtZXMgYWNjZXB0YW5jZSBvZiB0aGUgdGhlbiBhcHBsaWNhYmxlIHN0YW5kYXJkIHRlcm1zIGFuZCBjb25kaXRpb25zIG9mIHVzZSwgY2VydGlmaWNhdGUgcG9saWN5IGFuZCBjZXJ0aWZpY2F0aW9uIHByYWN0aWNlIHN0YXRlbWVudHMuMA0GCSqGSIb3DQEBBQUAA4IBAQBcNplMLXi37Yyb3PN3m/J20ncwT8EfhYOFG5k9RzfyqZtAjizUsZAS2L70c5vu0mQPy3lPNNiiPvl4/2vIB+x9OYOLUyDTOMSxv5pPCmv/K/xZpwUJfBdAVhEedNO3iyM7R6PVbyTi69G3cN8PReEnyvFteO3ntRcXqNx+IjXKJdXZD9Zr1KIkIxH3oayPc4FgxhtbCS+SsvhESPBgOJ4V9T0mZyCKM2r3DYLP3uujL/lTaltkwGMzd/c6ByxW69oPIQ7aunMZT7XZNn/Bh1XZp5m5MkL72NVxnn6hUrcbvZNCJBIqxw8dtk2cXmPIS4AXUKqK1drk/NAJBzewdXUh";

        private static readonly string[] AppleHostSuffixes = { ".apple.com", ".aaplimg.com" };

        // Server Authentication extended key usage.
        private const string ServerAuthOid = "1.3.6.1.5.5.7.3.1";

        private static readonly X509Certificate2 AppleRoot =
            new X509Certificate2(Convert.FromBase64String(AppleRootCaDer));

        private static int installed;

        /// <summary>
        /// Hooks certificate validation for every HttpWebRequest/WebClient in the process and
        /// lifts the two-connections-per-host default, which would otherwise queue the range
        /// requests of two monitors plus a preloading clip behind each other.
        /// </summary>
        public static void Install()
        {
            if (Interlocked.Exchange(ref installed, 1) == 1) return;

            // A 4.8-targeted build leaves this at SystemDefault, which already negotiates TLS 1.2+.
            // Only a legacy explicit list (SSL3/TLS 1.0) needs TLS 1.2 added, which Apple requires.
            var protocols = ServicePointManager.SecurityProtocol;
            if (protocols != SecurityProtocolType.SystemDefault && (protocols & SecurityProtocolType.Tls12) == 0)
                ServicePointManager.SecurityProtocol = protocols | SecurityProtocolType.Tls12;

            ServicePointManager.DefaultConnectionLimit = Math.Max(ServicePointManager.DefaultConnectionLimit, 16);
            ServicePointManager.ServerCertificateValidationCallback = Validate;
        }

        internal static bool Validate(object sender, X509Certificate certificate, X509Chain chain, SslPolicyErrors errors)
        {
            if (errors == SslPolicyErrors.None) return true;
            if (errors != SslPolicyErrors.RemoteCertificateChainErrors) return false;

            var request = sender as WebRequest;
            if (request == null || !IsAppleHost(request.RequestUri.Host)) return false;

            var accepted = ChainsToAppleRoot(certificate, chain);
            if (!accepted)
                Log.Write("rejected certificate for " + request.RequestUri.Host + ": "
                          + (certificate != null ? certificate.Subject : "(none)"));
            return accepted;
        }

        internal static bool IsAppleHost(string host)
        {
            if (string.IsNullOrEmpty(host)) return false;
            host = host.TrimEnd('.').ToLowerInvariant();
            foreach (var suffix in AppleHostSuffixes)
                if (host.EndsWith(suffix, StringComparison.Ordinal)) return true;
            return false;
        }

        /// <summary>
        /// True when <paramref name="certificate"/> chains, through the intermediates the server
        /// sent, to the bundled Apple Root CA, with no error other than that root being unknown
        /// to Windows.
        /// </summary>
        internal static bool ChainsToAppleRoot(X509Certificate certificate, X509Chain presented)
        {
            if (certificate == null) return false;

            try
            {
                using (var leaf = new X509Certificate2(certificate))
                using (var built = new X509Chain())
                {
                    var policy = built.ChainPolicy;
                    policy.RevocationMode = X509RevocationMode.NoCheck;
                    policy.VerificationFlags = X509VerificationFlags.AllowUnknownCertificateAuthority;
                    policy.ApplicationPolicy.Add(new Oid(ServerAuthOid));
                    policy.ExtraStore.Add(AppleRoot);
                    if (presented != null)
                        foreach (var element in presented.ChainElements)
                            policy.ExtraStore.Add(element.Certificate);

                    if (!built.Build(leaf)) return false;

                    var elements = built.ChainElements;
                    if (elements.Count < 2) return false;

                    var root = elements[elements.Count - 1].Certificate;
                    if (!SameBytes(root.RawData, AppleRoot.RawData)) return false;

                    foreach (var element in elements)
                        foreach (var status in element.ChainElementStatus)
                            if (status.Status != X509ChainStatusFlags.NoError
                                && status.Status != X509ChainStatusFlags.UntrustedRoot)
                                return false;

                    return true;
                }
            }
            catch (CryptographicException)
            {
                return false;
            }
        }

        private static bool SameBytes(byte[] a, byte[] b)
        {
            if (a == null || b == null || a.Length != b.Length) return false;
            for (int i = 0; i < a.Length; i++)
                if (a[i] != b[i]) return false;
            return true;
        }
    }
}
