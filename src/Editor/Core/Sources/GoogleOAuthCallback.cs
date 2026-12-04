#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace HolySheet.Core.Sources
{
    internal sealed class GoogleOAuthCallback : IDisposable
    {
        private readonly TcpListener listener = new TcpListener(IPAddress.Loopback, 0);

        public GoogleOAuthCallback()
        {
            listener.Start();
            RedirectUri = "http://127.0.0.1:" + ((IPEndPoint)listener.LocalEndpoint).Port + "/oauth/callback";
        }

        public string RedirectUri { get; }

        public async Task<string> WaitAsync(string state, CancellationToken cancellationToken)
        {
            using CancellationTokenRegistration registration = cancellationToken.Register(listener.Stop);
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                TcpClient client;
                try { client = await listener.AcceptTcpClientAsync().ConfigureAwait(false); }
                catch (Exception exception) when (exception is SocketException || exception is ObjectDisposedException || exception is InvalidOperationException)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    throw;
                }

                using (client)
                using (NetworkStream stream = client.GetStream())
                using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
                {
                    timeout.CancelAfter(TimeSpan.FromSeconds(5));
                    Dictionary<string, string>? query = null;
                    try
                    {
                        string headers = await ReadHeadersAsync(stream, timeout.Token).ConfigureAwait(false);
                        string[] lines = headers.Split(new[] { "\r\n" }, StringSplitOptions.None);
                        string[] request = lines[0].Split(' ');
                        if (request.Length == 3 && request[0] == "GET" && request[1].StartsWith("/oauth/callback?", StringComparison.Ordinal)
                            && Array.Exists(lines, line => string.Equals(line, "Host: " + new Uri(RedirectUri).Authority, StringComparison.OrdinalIgnoreCase)))
                        {
                            query = ParseQuery(request[1].Substring("/oauth/callback?".Length));
                        }
                    }
                    catch (Exception exception) when (exception is IOException || exception is FormatException || exception is OperationCanceledException)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                    }

                    bool valid = query != null && query.TryGetValue("state", out string? returned) && SameState(state, returned)
                        && (query.ContainsKey("code") != query.ContainsKey("error"));
                    string body = valid ? "Google sign-in received. You can return to HolySheet." : "This sign-in response is not valid. Return to the Google sign-in tab.";
                    byte[] response = Encoding.UTF8.GetBytes("HTTP/1.1 " + (valid ? "200 OK" : "400 Bad Request")
                        + "\r\nContent-Type: text/plain; charset=utf-8\r\nCache-Control: no-store\r\nReferrer-Policy: no-referrer\r\nConnection: close\r\nContent-Length: "
                        + Encoding.UTF8.GetByteCount(body) + "\r\n\r\n" + body);
                    try { await stream.WriteAsync(response, 0, response.Length, timeout.Token).ConfigureAwait(false); }
                    catch (Exception exception) when (exception is IOException || exception is OperationCanceledException) { }
                    cancellationToken.ThrowIfCancellationRequested();
                    if (!valid) continue;
                    if (query!.ContainsKey("error")) throw new InvalidOperationException("Google sign-in was not approved. Try again and allow the requested access.");
                    string code = query["code"];
                    if (string.IsNullOrWhiteSpace(code)) throw new InvalidOperationException("Google returned no authorization code. Try signing in again.");
                    return code;
                }
            }
        }

        private static async Task<string> ReadHeadersAsync(NetworkStream stream, CancellationToken cancellationToken)
        {
            byte[] bytes = new byte[16384];
            int count = 0;
            while (count < bytes.Length)
            {
                int read = await stream.ReadAsync(bytes, count, bytes.Length - count, cancellationToken).ConfigureAwait(false);
                if (read == 0) throw new IOException("Incomplete HTTP request.");
                count += read;
                string text = Encoding.ASCII.GetString(bytes, 0, count);
                int end = text.IndexOf("\r\n\r\n", StringComparison.Ordinal);
                if (end >= 0) return text.Substring(0, end);
            }

            throw new IOException("HTTP request headers are too large.");
        }

        internal static Dictionary<string, string> ParseQuery(string query)
        {
            var result = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (string part in query.TrimStart('?').Split('&'))
            {
                int separator = part.IndexOf('=');
                if (separator < 1) continue;
                string name = Uri.UnescapeDataString(part.Substring(0, separator).Replace('+', ' '));
                string value = Uri.UnescapeDataString(part.Substring(separator + 1).Replace('+', ' '));
                if (result.ContainsKey(name)) throw new FormatException("Duplicate OAuth response parameter.");
                result.Add(name, value);
            }

            return result;
        }

        private static bool SameState(string expected, string actual)
        {
            int difference = expected.Length ^ actual.Length;
            for (int i = 0; i < expected.Length; i++) difference |= expected[i] ^ (i < actual.Length ? actual[i] : 0);
            return difference == 0;
        }

        public void Dispose() => listener.Stop();
    }
}
