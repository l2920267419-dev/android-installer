using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace AndroidInstaller.Services
{
    /// <summary>
    /// A tiny local IPC channel used to hand files (or an activation request)
    /// from a second process to the already-running instance. The pipe is
    /// restricted to the current user and carries one JSON message per client.
    /// </summary>
    public static class SingleInstanceIpc
    {
        public const string PipeName = "AndroidInstaller.SingleInstance.Pipe";
        public const string ActivateAction = "activate";
        public const string FilesAction = "files";

        public sealed class Message
        {
            public string Action { get; set; } = ActivateAction;
            public string[] Files { get; set; } = Array.Empty<string>();
        }

        public static bool TrySend(IEnumerable<string> files, int timeoutMs = 2500)
        {
            try
            {
                using var client = new NamedPipeClientStream(
                    ".", PipeName, PipeDirection.Out, PipeOptions.Asynchronous);

                client.Connect(timeoutMs);

                var paths = (files ?? Array.Empty<string>())
                    .Where(path => !string.IsNullOrWhiteSpace(path))
                    .ToArray();

                var message = new Message
                {
                    Action = paths.Length > 0 ? FilesAction : ActivateAction,
                    Files = paths
                };

                using var writer = new StreamWriter(
                    client, new UTF8Encoding(false), 1024, leaveOpen: true)
                {
                    AutoFlush = true
                };
                writer.WriteLine(JsonSerializer.Serialize(message));
                writer.Flush();
                return true;
            }
            catch
            {
                return false;
            }
        }

        public sealed class Server : IDisposable
        {
            private readonly Action<string[]> _onFiles;
            private readonly Action _onActivate;
            private readonly CancellationTokenSource _stop = new CancellationTokenSource();
            private Task _loop;

            public Server(Action<string[]> onFiles, Action onActivate)
            {
                _onFiles = onFiles;
                _onActivate = onActivate;
            }

            public void Start()
            {
                if (_loop != null) return;
                _loop = Task.Run(AcceptLoopAsync);
            }

            private async Task AcceptLoopAsync()
            {
                while (!_stop.IsCancellationRequested)
                {
                    try
                    {
                        using var server = new NamedPipeServerStream(
                            PipeName,
                            PipeDirection.In,
                            1,
                            PipeTransmissionMode.Byte,
                            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);

                        await server.WaitForConnectionAsync(_stop.Token).ConfigureAwait(false);

                        using var reader = new StreamReader(
                            server, Encoding.UTF8, detectEncodingFromByteOrderMarks: false,
                            1024, leaveOpen: true);

                        var line = await reader.ReadLineAsync().ConfigureAwait(false);
                        if (string.IsNullOrWhiteSpace(line)) continue;

                        Message message;
                        try
                        {
                            message = JsonSerializer.Deserialize<Message>(line);
                        }
                        catch
                        {
                            continue;
                        }

                        if (message == null) continue;
                        if (string.Equals(message.Action, FilesAction, StringComparison.OrdinalIgnoreCase) &&
                            message.Files != null && message.Files.Length > 0)
                        {
                            _onFiles?.Invoke(message.Files);
                        }
                        else
                        {
                            _onActivate?.Invoke();
                        }
                    }
                    catch (OperationCanceledException)
                    {
                        break;
                    }
                    catch
                    {
                        // A malformed/disconnected client must not kill the server.
                        try { await Task.Delay(250, _stop.Token).ConfigureAwait(false); }
                        catch (OperationCanceledException) { break; }
                    }
                }
            }

            public void Dispose()
            {
                try { _stop.Cancel(); } catch { }
                try { _stop.Dispose(); } catch { }
            }
        }
    }
}
