using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace Pisces
{
    // Lightweight 127.0.0.1 HTTP bridge so local or HTTPS web pages can trigger Pisces translation directly.
    internal sealed class LocalBridgeServer : IDisposable
    {
        internal const int Port = 18648;
        internal const string TranslatePath = "/translate";
        const int MaxHeaderBytes = 16 * 1024;
        const int MaxBodyBytes = 64 * 1024;

        readonly Action<string, string, int?, System.Drawing.Point?> onTranslate;
        readonly CancellationTokenSource stop = new CancellationTokenSource();
        TcpListener listener;

        sealed class BridgePoint
        {
            public double? x { get; set; }
            public double? y { get; set; }
        }

        sealed class BridgeRequest
        {
            public string source { get; set; }
            public string action { get; set; }
            public string label { get; set; }
            public string text { get; set; }
            public string context { get; set; }
            public int? contextOffset { get; set; }
            public string paperTitle { get; set; }
            public string combo { get; set; }
            public BridgePoint anchor { get; set; }
            public double? screenX { get; set; }
            public double? screenY { get; set; }
        }

        internal LocalBridgeServer(Action<string, string, int?, System.Drawing.Point?> onTranslate)
        {
            this.onTranslate = onTranslate;
        }

        internal bool Start(out string error)
        {
            error = null;
            try
            {
                listener = new TcpListener(IPAddress.Loopback, Port);
                listener.Start();
                Task.Run(() => AcceptLoop(stop.Token));
                return true;
            }
            catch (SocketException ex)
            {
                listener = null;
                error = "127.0.0.1:" + Port + " 已被占用，网页划词联动暂不可用。(" + ex.SocketErrorCode + ")";
                System.Diagnostics.Debug.WriteLine("Pisces LocalBridgeServer: " + error);
                return false;
            }
            catch (Exception ex)
            {
                listener = null;
                error = "本地 HTTP 接口启动失败：" + ex.Message;
                System.Diagnostics.Debug.WriteLine("Pisces LocalBridgeServer: " + error);
                return false;
            }
        }

        async Task AcceptLoop(CancellationToken token)
        {
            while (!token.IsCancellationRequested)
            {
                TcpClient client;
                try
                {
                    client = await listener.AcceptTcpClientAsync().ConfigureAwait(false);
                }
                catch (ObjectDisposedException) { break; }
                catch (SocketException) { if (token.IsCancellationRequested) break; continue; }
                catch (InvalidOperationException) { break; }

                var _ = Task.Run(() => HandleClient(client));
            }
        }

        async Task HandleClient(TcpClient client)
        {
            using (client)
            {
                client.ReceiveTimeout = 5000;
                client.SendTimeout = 5000;
                try
                {
                    using (var stream = client.GetStream())
                    {
                        var headerBuf = new MemoryStream();
                        var buf = new byte[4096];
                        int headerEnd = -1;
                        while (headerEnd < 0)
                        {
                            int n = await stream.ReadAsync(buf, 0, buf.Length).ConfigureAwait(false);
                            if (n <= 0) return;
                            headerBuf.Write(buf, 0, n);
                            if (headerBuf.Length > MaxHeaderBytes)
                            {
                                await WriteResponse(stream, 413, "Payload Too Large", "{\"ok\":false,\"error\":\"headers too large\"}").ConfigureAwait(false);
                                return;
                            }
                            headerEnd = FindHeaderEnd(headerBuf.GetBuffer(), (int)headerBuf.Length);
                        }

                        byte[] raw = headerBuf.GetBuffer();
                        int rawLen = (int)headerBuf.Length;
                        string headerText = Encoding.ASCII.GetString(raw, 0, headerEnd);
                        string[] lines = headerText.Split(new[] { "\r\n" }, StringSplitOptions.None);
                        if (lines.Length == 0) return;

                        string[] parts = lines[0].Split(' ');
                        if (parts.Length < 2)
                        {
                            await WriteResponse(stream, 400, "Bad Request", "{\"ok\":false,\"error\":\"bad request\"}").ConfigureAwait(false);
                            return;
                        }

                        string method = parts[0].ToUpperInvariant();
                        string path = parts[1];
                        int q = path.IndexOf('?');
                        if (q >= 0) path = path.Substring(0, q);
                        path = path.TrimEnd('/');
                        if (path.Length == 0) path = "/";

                        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                        for (int i = 1; i < lines.Length; i++)
                        {
                            int colon = lines[i].IndexOf(':');
                            if (colon > 0)
                                headers[lines[i].Substring(0, colon).Trim()] = lines[i].Substring(colon + 1).Trim();
                        }

                        if (method == "OPTIONS")
                        {
                            await WriteResponse(stream, 200, "OK", "{\"ok\":true}").ConfigureAwait(false);
                            return;
                        }

                        if (!String.Equals(path, TranslatePath, StringComparison.OrdinalIgnoreCase))
                        {
                            await WriteResponse(stream, 404, "Not Found", "{\"ok\":false,\"error\":\"not found\"}").ConfigureAwait(false);
                            return;
                        }

                        if (method != "POST")
                        {
                            await WriteResponse(stream, 405, "Method Not Allowed", "{\"ok\":false,\"error\":\"method not allowed\"}").ConfigureAwait(false);
                            return;
                        }

                        int contentLength = 0;
                        string lenValue;
                        if (headers.TryGetValue("Content-Length", out lenValue))
                        {
                            if (!int.TryParse(lenValue, out contentLength) || contentLength < 0)
                            {
                                await WriteResponse(stream, 400, "Bad Request", "{\"ok\":false,\"error\":\"invalid content-length\"}").ConfigureAwait(false);
                                return;
                            }
                            if (contentLength > MaxBodyBytes)
                            {
                                await WriteResponse(stream, 413, "Payload Too Large", "{\"ok\":false,\"error\":\"body too large\"}").ConfigureAwait(false);
                                return;
                            }
                        }

                        int bodyStart = headerEnd + 4;
                        int already = rawLen - bodyStart;
                        byte[] bodyBytes;
                        if (contentLength > 0)
                        {
                            bodyBytes = new byte[contentLength];
                            int copied = Math.Min(already, contentLength);
                            if (copied > 0) Buffer.BlockCopy(raw, bodyStart, bodyBytes, 0, copied);
                            while (copied < contentLength)
                            {
                                int n = await stream.ReadAsync(bodyBytes, copied, contentLength - copied).ConfigureAwait(false);
                                if (n <= 0) break;
                                copied += n;
                            }
                        }
                        else if (already > 0)
                        {
                            bodyBytes = new byte[already];
                            Buffer.BlockCopy(raw, bodyStart, bodyBytes, 0, already);
                        }
                        else
                        {
                            bodyBytes = new byte[0];
                        }

                        string bodyText = Encoding.UTF8.GetString(bodyBytes).Trim();
                        BridgeRequest req = null;
                        bool parsed = false;
                        try
                        {
                            req = new JavaScriptSerializer().Deserialize<BridgeRequest>(bodyText);
                            parsed = true;
                        }
                        catch { }
                        if (!parsed)
                        {
                            await WriteResponse(stream, 400, "Bad Request", "{\"ok\":false,\"error\":\"invalid json\"}").ConfigureAwait(false);
                            return;
                        }

                        string rawText = req == null || req.text == null ? "" : req.text;
                        string trimmed = rawText.Trim();
                        if (trimmed.Length == 0)
                        {
                            await WriteResponse(stream, 400, "Bad Request", "{\"ok\":false,\"error\":\"empty text\"}").ConfigureAwait(false);
                            return;
                        }
                        if (trimmed.Length > SelectionCapture.MaxSelection)
                        {
                            await WriteResponse(stream, 400, "Bad Request", "{\"ok\":false,\"error\":\"text too long\"}").ConfigureAwait(false);
                            return;
                        }

                        string context = req.context ?? "";
                        System.Drawing.Point? anchor = null;
                        if (req.anchor != null && req.anchor.x.HasValue && req.anchor.y.HasValue)
                            anchor = new System.Drawing.Point((int)Math.Round(req.anchor.x.Value), (int)Math.Round(req.anchor.y.Value));
                        else if (req.screenX.HasValue && req.screenY.HasValue)
                            anchor = new System.Drawing.Point((int)Math.Round(req.screenX.Value), (int)Math.Round(req.screenY.Value));
                        onTranslate(rawText, context, req.contextOffset, anchor);
                        await WriteResponse(stream, 200, "OK", "{\"ok\":true}").ConfigureAwait(false);
                    }
                }
                catch
                {
                    // Ignore client disconnects and malformed sockets.
                }
            }
        }

        static int FindHeaderEnd(byte[] data, int length)
        {
            for (int i = 0; i <= length - 4; i++)
            {
                if (data[i] == '\r' && data[i + 1] == '\n' && data[i + 2] == '\r' && data[i + 3] == '\n')
                    return i;
            }
            return -1;
        }

        static async Task WriteResponse(NetworkStream stream, int statusCode, string reason, string jsonBody)
        {
            byte[] body = Encoding.UTF8.GetBytes(jsonBody);
            string head =
                "HTTP/1.1 " + statusCode + " " + reason + "\r\n" +
                "Access-Control-Allow-Origin: *\r\n" +
                "Access-Control-Allow-Methods: POST, OPTIONS\r\n" +
                "Access-Control-Allow-Headers: Content-Type\r\n" +
                "Access-Control-Allow-Private-Network: true\r\n" +
                "Content-Type: application/json; charset=utf-8\r\n" +
                "Content-Length: " + body.Length + "\r\n" +
                "Connection: close\r\n\r\n";
            byte[] headBytes = Encoding.ASCII.GetBytes(head);
            await stream.WriteAsync(headBytes, 0, headBytes.Length).ConfigureAwait(false);
            if (body.Length > 0)
                await stream.WriteAsync(body, 0, body.Length).ConfigureAwait(false);
            await stream.FlushAsync().ConfigureAwait(false);
        }

        public void Dispose()
        {
            stop.Cancel();
            try { if (listener != null) listener.Stop(); } catch { }
            stop.Dispose();
        }
    }
}
