using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace ParallelsApp
{
    public sealed class LocalBridgeServer : IDisposable
    {
        public const int DefaultPort = 47832;

        private readonly int _port;
        private TcpListener _listener;
        private volatile bool _running;

        public event Action<CapturePayload> CaptureReceived;
        public event Action FocusRequested;

        public bool IsRunning
        {
            get { return _running; }
        }

        public int Port
        {
            get { return _port; }
        }

        public LocalBridgeServer(int port)
        {
            _port = port;
        }

        public bool Start()
        {
            if (_running) return true;
            try
            {
                _listener = new TcpListener(IPAddress.Loopback, _port);
                _listener.Start();
                _running = true;
                Task.Run(delegate() { return AcceptLoopAsync(); });
                return true;
            }
            catch
            {
                _running = false;
                return false;
            }
        }

        private async Task AcceptLoopAsync()
        {
            while (_running)
            {
                TcpClient client = null;
                try
                {
                    client = await _listener.AcceptTcpClientAsync();
                    TcpClient captured = client;
                    Task ignored = Task.Run(delegate() { HandleClient(captured); });
                }
                catch
                {
                    if (client != null)
                    {
                        try { client.Close(); } catch { }
                    }
                    if (!_running) break;
                }
            }
        }

        private void HandleClient(TcpClient client)
        {
            using (client)
            {
                client.ReceiveTimeout = 5000;
                client.SendTimeout = 5000;

                try
                {
                    using (NetworkStream stream = client.GetStream())
                    {
                        string method;
                        string path;
                        string body;
                        if (!TryReadHttpRequest(stream, out method, out path, out body))
                        {
                            return;
                        }

                        if (string.Equals(method, "OPTIONS", StringComparison.OrdinalIgnoreCase))
                        {
                            WriteHttpResponse(stream, 204, "No Content", "");
                            return;
                        }

                        if (string.Equals(path, "/ping", StringComparison.OrdinalIgnoreCase))
                        {
                            WriteHttpResponse(stream, 200, "OK", "{\"ok\":true,\"app\":\"Parallels\",\"port\":" + _port + "}");
                            return;
                        }

                        if (string.Equals(path, "/focus", StringComparison.OrdinalIgnoreCase))
                        {
                            Action focusHandler = FocusRequested;
                            if (focusHandler != null)
                            {
                                try { focusHandler(); } catch { }
                            }
                            WriteHttpResponse(stream, 200, "OK", "{\"ok\":true}");
                            return;
                        }

                        if (string.Equals(path, "/capture", StringComparison.OrdinalIgnoreCase) &&
                            string.Equals(method, "POST", StringComparison.OrdinalIgnoreCase))
                        {
                            JavaScriptSerializer ser = new JavaScriptSerializer();
                            CapturePayload payload = ser.Deserialize<CapturePayload>(body ?? "{}");

                            if (payload == null || string.IsNullOrWhiteSpace(payload.url))
                            {
                                WriteHttpResponse(stream, 400, "Bad Request", "{\"ok\":false,\"error\":\"Invalid URL\"}");
                                return;
                            }

                            Uri parsed;
                            if (!Uri.TryCreate(payload.url.Trim(), UriKind.Absolute, out parsed) ||
                                (!string.Equals(parsed.Scheme, "http", StringComparison.OrdinalIgnoreCase) &&
                                 !string.Equals(parsed.Scheme, "https", StringComparison.OrdinalIgnoreCase)))
                            {
                                WriteHttpResponse(stream, 400, "Bad Request", "{\"ok\":false,\"error\":\"Unsupported scheme\"}");
                                return;
                            }

                            Action<CapturePayload> capHandler = CaptureReceived;
                            if (capHandler != null)
                            {
                                try { capHandler(payload); } catch { }
                            }

                            WriteHttpResponse(stream, 200, "OK", "{\"ok\":true,\"accepted\":true}");
                            return;
                        }

                        WriteHttpResponse(stream, 404, "Not Found", "{\"ok\":false,\"error\":\"Not found\"}");
                    }
                }
                catch
                {
                }
            }
        }

        private static bool TryReadHttpRequest(NetworkStream stream, out string method, out string path, out string body)
        {
            method = "";
            path = "";
            body = "";

            MemoryStream headerBuf = new MemoryStream();
            int b;
            int state = 0;
            while ((b = stream.ReadByte()) != -1)
            {
                headerBuf.WriteByte((byte)b);
                if (headerBuf.Length > 32768) return false;

                if (state == 0 && b == '\r') state = 1;
                else if (state == 1 && b == '\n') state = 2;
                else if (state == 2 && b == '\r') state = 3;
                else if (state == 3 && b == '\n') { state = 4; break; }
                else state = (b == '\r') ? 1 : 0;
            }

            if (state != 4) return false;

            string headerText = Encoding.ASCII.GetString(headerBuf.ToArray());
            string[] lines = headerText.Split(new string[] { "\r\n" }, StringSplitOptions.None);
            if (lines.Length == 0 || string.IsNullOrEmpty(lines[0])) return false;

            string[] reqParts = lines[0].Split(' ');
            if (reqParts.Length < 2) return false;

            method = reqParts[0].Trim();
            path = reqParts[1].Trim();
            int qIdx = path.IndexOf('?');
            if (qIdx >= 0) path = path.Substring(0, qIdx);

            int contentLength = 0;
            for (int i = 1; i < lines.Length; i++)
            {
                string line = lines[i];
                if (string.IsNullOrEmpty(line)) break;
                int colon = line.IndexOf(':');
                if (colon > 0)
                {
                    string key = line.Substring(0, colon).Trim();
                    string val = line.Substring(colon + 1).Trim();
                    if (string.Equals(key, "Content-Length", StringComparison.OrdinalIgnoreCase))
                    {
                        int.TryParse(val, NumberStyles.Integer, CultureInfo.InvariantCulture, out contentLength);
                    }
                }
            }

            if (contentLength > 0 && contentLength <= 1048576)
            {
                byte[] bodyBytes = new byte[contentLength];
                int totalRead = 0;
                while (totalRead < contentLength)
                {
                    int r = stream.Read(bodyBytes, totalRead, contentLength - totalRead);
                    if (r <= 0) break;
                    totalRead += r;
                }
                body = Encoding.UTF8.GetString(bodyBytes, 0, totalRead);
            }

            return true;
        }

        private static void WriteHttpResponse(NetworkStream stream, int statusCode, string reason, string jsonBody)
        {
            byte[] payload = Encoding.UTF8.GetBytes(jsonBody ?? "");
            StringBuilder sb = new StringBuilder();
            sb.AppendFormat("HTTP/1.1 {0} {1}\r\n", statusCode, reason);
            sb.Append("Content-Type: application/json; charset=utf-8\r\n");
            sb.AppendFormat("Content-Length: {0}\r\n", payload.Length);
            sb.Append("Access-Control-Allow-Origin: *\r\n");
            sb.Append("Access-Control-Allow-Methods: GET, POST, OPTIONS\r\n");
            sb.Append("Access-Control-Allow-Headers: Content-Type\r\n");
            sb.Append("Access-Control-Allow-Private-Network: true\r\n");
            sb.Append("Connection: close\r\n\r\n");

            byte[] headerBytes = Encoding.ASCII.GetBytes(sb.ToString());
            stream.Write(headerBytes, 0, headerBytes.Length);
            if (payload.Length > 0)
            {
                stream.Write(payload, 0, payload.Length);
            }
            stream.Flush();
        }

        public void Dispose()
        {
            _running = false;
            if (_listener != null)
            {
                try { _listener.Stop(); } catch { }
            }
        }
    }
}
