using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net.WebSockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace NvidiaDeck
{
    internal static class Program
    {
        static readonly JavaScriptSerializer Json = new JavaScriptSerializer();

        static async Task<string> Receive(ClientWebSocket socket)
        {
            var buffer = new ArraySegment<byte>(new byte[4096]);
            using (var message = new MemoryStream())
            {
                while (true)
                {
                    var part = await socket.ReceiveAsync(buffer, CancellationToken.None).ConfigureAwait(false);
                    if (part.MessageType == WebSocketMessageType.Close) return null;
                    if (part.MessageType != WebSocketMessageType.Text || message.Length + part.Count > 1024 * 1024)
                        throw new InvalidDataException("Invalid OpenDeck frame");
                    message.Write(buffer.Array, 0, part.Count);
                    if (part.EndOfMessage) return Encoding.UTF8.GetString(message.ToArray());
                }
            }
        }

        static void Send(ClientWebSocket socket, object message)
        {
            var data = new ArraySegment<byte>(Encoding.UTF8.GetBytes(Json.Serialize(message)));
            using (var timeout = new CancellationTokenSource(3000))
                socket.SendAsync(data, WebSocketMessageType.Text, true, timeout.Token).GetAwaiter().GetResult();
        }

        static string Field(Dictionary<string, object> message, string name)
        {
            object value;
            return message.TryGetValue(name, out value) ? value as string : null;
        }

        static void Listen(ClientWebSocket socket, RecordingStatus source)
        {
            var controls = new Controls(Hotkeys.Send, message => Send(socket, message));
            var clock = Stopwatch.StartNew();
            var incoming = Receive(socket);
            Task<bool?> sample = null;
            long sampledGeneration = 0, nextRead = 0;
            string previousError = null;
            try
            {
                while (socket.State == WebSocketState.Open)
                {
                    if (controls.NeedsStatus && sample == null && clock.ElapsedMilliseconds >= nextRead)
                    {
                        sampledGeneration = controls.Generation;
                        sample = Task.Run(new Func<bool?>(source.Read));
                    }
                    if (sample != null && sample.IsCompleted)
                    {
                        bool? active = sample.GetAwaiter().GetResult();
                        sample = null;
                        controls.Observe(sampledGeneration, active);
                        if (source.LastError != null && source.LastError != previousError)
                            Console.Error.WriteLine("NVIDIA status: " + source.LastError);
                        previousError = source.LastError;
                        if (sampledGeneration == controls.Generation)
                            nextRead = clock.ElapsedMilliseconds + (active.HasValue ? 650 : 2000);
                    }
                    if (!incoming.IsCompleted)
                    {
                        int wait = controls.NeedsStatus ? (int)Math.Max(0, Math.Min(2000, nextRead - clock.ElapsedMilliseconds)) : Timeout.Infinite;
                        if (sample == null) incoming.Wait(wait);
                        else Task.WaitAny(incoming, sample);
                    }
                    if (!incoming.IsCompleted) continue;
                    string text = incoming.GetAwaiter().GetResult();
                    if (text == null) break;
                    var message = Json.DeserializeObject(text) as Dictionary<string, object>;
                    if (message != null)
                    {
                        bool visible = controls.NeedsStatus;
                        long before = controls.Generation;
                        controls.Handle(Field(message, "event"), Field(message, "action"), Field(message, "context"));
                        if (before != controls.Generation) nextRead = clock.ElapsedMilliseconds + 250;
                        if (!visible && controls.NeedsStatus) nextRead = 0;
                    }
                    incoming = Receive(socket);
                }
            }
            finally { if (sample != null) sample.GetAwaiter().GetResult(); }
        }

        static int Probe(RecordingStatus source)
        {
            bool? recording = source.Read();
            Console.WriteLine(Json.Serialize(new { recordingActive = recording, error = source.LastError,
                overlayKeys = Hotkeys.Configured(Controls.Overlay), screenshotKeys = Hotkeys.Configured(Controls.Screenshot),
                recordKeys = Hotkeys.Configured(Controls.Record) }));
            return recording.HasValue ? 0 : 3;
        }

        public static int Main(string[] args)
        {
            try
            {
                using (var source = new RecordingStatus())
                {
                    if (args.Length == 1 && args[0] == "--probe") return Probe(source);
                    var options = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    for (int i = 0; i + 1 < args.Length; i += 2) options[args[i].TrimStart('-')] = args[i + 1];
                    string portText, uuid, registration;
                    int port;
                    if (!options.TryGetValue("port", out portText) || !Int32.TryParse(portText, out port) || port < 1 || port > 65535 ||
                        !options.TryGetValue("pluginUUID", out uuid) || !options.TryGetValue("registerEvent", out registration)) return 2;
                    using (var socket = new ClientWebSocket())
                    {
                        socket.Options.Proxy = null;
                        using (var timeout = new CancellationTokenSource(5000))
                            socket.ConnectAsync(new Uri("ws://127.0.0.1:" + port), timeout.Token).GetAwaiter().GetResult();
                        Send(socket, new { @event = registration, uuid = uuid });
                        Listen(socket, source);
                        if (socket.State == WebSocketState.CloseReceived)
                            using (var timeout = new CancellationTokenSource(1000))
                                socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "", timeout.Token).GetAwaiter().GetResult();
                    }
                }
                return 0;
            }
            catch (Exception error) { Console.Error.WriteLine(error.GetBaseException().Message); return 1; }
        }
    }
}
