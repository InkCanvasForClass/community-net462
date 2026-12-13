using Ink_Canvas.Helpers;
using Ink_Canvas.Helpers.CustomLinkage;
using InkCanvasLinkage.Core;
using Newtonsoft.Json;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Ink;
using System.Windows.Input;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        CheckPipe();
        CheckSession();
        CheckFirstConnectedSource();
        CheckInkReplacement();
        Console.WriteLine("Linkage self-checks passed.");
    }

    private static void CheckPipe()
    {
        string pipeName = $"InkCanvas.Linkage.SelfTests.{Guid.NewGuid():N}";
        using var source = new CustomPresentationLinkSource((_, _) => { }, pipeName);
        source.StartMonitoring();

        using var unfinished = Connect(pipeName, "test.viewer");
        Check(!source.IsConnected, "Hello alone must not publish a connection.");
        // Keep the first client open while the listener times out and accepts the next client.
        using var peer = Connect(pipeName, "test.viewer", 9000);
        Check(!source.IsConnected, "A new client must also wait for its first valid state.");
        int invalidSnapshots = 0;
        source.StateChanged += state =>
        {
            if (state.CurrentSlide == int.MaxValue) Interlocked.Increment(ref invalidSnapshots);
        };
        Send(peer, State(int.MaxValue));
        Send(peer, State(7));
        WaitFor(() => source.State.CurrentSlide == 7, "First valid snapshot was not applied.");
        Check(Volatile.Read(ref invalidSnapshots) == 0, "An invalid snapshot was published.");
        Check(source.IsConnected && source.IsInSlideShow && source.SlidesCount == 0, "Unknown slide total was lost.");
        Check(!source.TryNavigateToSlide(int.MaxValue), "Out-of-range navigation was accepted.");

        var command = Task.Run(source.TryNavigateNext);
        var frame = Receive(peer);
        Check(frame.Type == "command" && frame.Command == "next", "Next command was not delivered.");
        Check(command.Wait(4000) && !command.Result, "A command without a reply did not time out.");

        command = Task.Run(source.TryNavigateNext);
        frame = Receive(peer);
        Send(peer, new CustomLinkMessage { Type = "result", RequestId = frame.RequestId, Ok = true });
        Check(command.Wait(4000) && command.Result, "A later command could not complete.");

        source.StopMonitoring();
        Check(!source.IsConnected && source.Capabilities == PresentationCapabilities.None, "Stop did not clear the source.");
        source.StartMonitoring();
        using var restarted = Connect(pipeName, "test/viewer");
        Send(restarted, State(8));
        WaitFor(() => source.State.CurrentSlide == 8, "A restarted listener did not accept a new state.");
        string restartedKey = source.State.Presentation.FullName;
        Check(restartedKey.StartsWith("custom://", StringComparison.Ordinal)
            && restartedKey.Substring("custom://".Length).IndexOf('/') < 0,
            "IDs containing a separator must use the unambiguous storage key.");
    }

    private static void CheckSession()
    {
        var session = new PresentationLinkSession();
        session.Update(true, true, 1, new PresentationMetadata("Legacy", "legacy.pptx", 2));
        const string key = "custom://test.viewer/deck";
        session.Update(true, true, 7, new PresentationMetadata("Draft", key, 0), key);
        var id = session.State.PresentationSessionId;
        session.Update(true, true, 7, new PresentationMetadata("Final", key, 0), key);
        Check(session.State.Presentation.Name == "Final" && session.State.PresentationSessionId == id,
            "Renaming the document must update its title and preserve its session.");

        var pages = new List<int>();
        session.SlideShowNextSlide += state => pages.Add(state.CurrentSlide);
        session.Update(true, true, 0, new PresentationMetadata("Final", key, 0), key);
        session.Update(true, true, 8, new PresentationMetadata("Final", key, 0), key);
        Check(pages.Count == 2 && pages[0] == 0 && pages[1] == 8, "Unknown-page transition was not delivered in order.");
    }

    private static void CheckFirstConnectedSource()
    {
        string firstPipe = $"InkCanvas.Linkage.SelfTests.{Guid.NewGuid():N}";
        string secondPipe = $"InkCanvas.Linkage.SelfTests.{Guid.NewGuid():N}";
        var first = new CustomPresentationLinkSource(null, firstPipe);
        var second = new CustomPresentationLinkSource(null, secondPipe);
        using var sources = new FirstConnectedPresentationLinkSource();
        var transitions = new ConcurrentQueue<string>();
        sources.PresentationOpen += state => transitions.Enqueue($"open:{state.CurrentSlide}");
        sources.SlideShowBegin += state => transitions.Enqueue($"begin:{state.CurrentSlide}");
        sources.SlideShowEnd += state => transitions.Enqueue($"end:{state.CurrentSlide}");
        sources.PresentationClose += state => transitions.Enqueue($"close:{state.CurrentSlide}");
        sources.SetSources(first, second);
        sources.StartMonitoring();

        // Either source can win regardless of registration order; hello alone does not qualify.
        using var firstPeer = Connect(firstPipe, "first");
        using var secondPeer = Connect(secondPipe, "second");
        Send(secondPeer, State(7));
        WaitFor(() => sources.State.CurrentSlide == 7, "The first valid connection did not take over.");
        Send(firstPeer, State(2));
        WaitFor(() => first.IsConnected, "The standby source could not connect.");
        Send(firstPeer, State(3));
        WaitFor(() => first.State.CurrentSlide == 3, "The standby source could not update.");
        Check(ReferenceEquals(sources.ActiveSource, second) && sources.State.CurrentSlide == 7,
            "A standby update replaced the active source.");
        var command = Task.Run(sources.TryNavigateNext);
        var frame = Receive(secondPeer);
        Send(secondPeer, new CustomLinkMessage { Type = "result", RequestId = frame.RequestId, Ok = true });
        Check(command.Wait(4000) && command.Result, "Navigation was not routed to the active source.");

        secondPeer.Dispose();
        WaitFor(() => transitions.Contains("begin:3"), "Disconnect did not promote the latest standby snapshot.");
        Check(transitions.SequenceEqual(new[] { "open:7", "begin:7", "end:7", "close:7", "open:3", "begin:3" }),
            "Handoff must end and close the old document before opening the next one.");
        using var reconnectedPeer = Connect(secondPipe, "second");
        Send(reconnectedPeer, State(8));
        WaitFor(() => second.IsConnected, "The former owner could not reconnect.");
        Check(ReferenceEquals(sources.ActiveSource, first), "Reconnecting preempted the current owner.");

        sources.SetSources(second);
        Check(!first.IsConnected, "Disabling the owner did not stop its listener.");
        WaitFor(() => ReferenceEquals(sources.ActiveSource, second) && sources.State.CurrentSlide == 8,
            "Disabling the owner did not promote the standby source without reconnecting it.");
        sources.SetSources();
        Check(!sources.IsConnected && !sources.HasSources && !second.IsConnected,
            "Disabling both sources did not clear the session or stop monitoring.");
    }

    private static void CheckInkReplacement()
    {
        string root = Path.Combine(Path.GetTempPath(), $"InkCanvas.Linkage.SelfTests.{Guid.NewGuid():N}");
        try
        {
            using var manager = new PPTInkManager { AutoSaveLocation = root };
            var document = new PresentationMetadata("Test deck", "custom://test.viewer/deck", 0);
            var stroke = new Stroke(new StylusPointCollection { new StylusPoint(1, 1), new StylusPoint(2, 2) });
            var ink = new StrokeCollection { stroke };
            manager.InitializePresentation(document);
            manager.ForceSaveSlideStrokes(999999, ink);
            manager.SaveAllStrokesToFile();

            manager.IsAutoSaveEnabled = false;
            manager.InitializePresentation(document);
            manager.ReplaceAllSlideStrokes(new Dictionary<int, StrokeCollection> { [7] = ink });
            manager.IsAutoSaveEnabled = true;
            manager.SaveAllStrokesToFile();
            manager.InitializePresentation(document);
            Check(manager.LoadSlideStrokes(7).Count == 1 && manager.LoadSlideStrokes(999999).Count == 0,
                "Restored ink did not replace omitted disk pages.");
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    private static NamedPipeClientStream Connect(string pipeName, string sourceId, int timeout = 4000)
    {
        var peer = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
        try
        {
            peer.Connect(timeout);
            Send(peer, new CustomLinkMessage
            {
                Type = "hello", Version = 1, SourceId = sourceId,
                Capabilities = new List<string> { "currentPage", "next", "goTo" }
            });
            Check(Receive(peer).Type == "helloAck", "Handshake acknowledgement missing.");
            return peer;
        }
        catch { peer.Dispose(); throw; }
    }

    private static CustomLinkMessage State(int page) => new CustomLinkMessage
    {
        Type = "state", DocumentId = "deck", IsPresenting = true, CurrentPage = page
    };

    private static void Send(Stream pipe, CustomLinkMessage message)
    {
        byte[] body = Encoding.UTF8.GetBytes(JsonConvert.SerializeObject(message));
        pipe.Write(BitConverter.GetBytes(body.Length), 0, 4);
        pipe.Write(body, 0, body.Length);
    }

    private static CustomLinkMessage Receive(Stream pipe)
    {
        using var timeout = new CancellationTokenSource(3000);
        using var abort = timeout.Token.Register(pipe.Dispose);
        int length = BitConverter.ToInt32(Read(pipe, 4), 0);
        Check(length > 0 && length <= 64 * 1024, "Unexpected response length.");
        return JsonConvert.DeserializeObject<CustomLinkMessage>(Encoding.UTF8.GetString(Read(pipe, length)));
    }

    private static byte[] Read(Stream pipe, int length)
    {
        var bytes = new byte[length];
        int offset = 0;
        while (offset < length)
        {
            int read = pipe.ReadAsync(bytes, offset, length - offset).GetAwaiter().GetResult();
            if (read == 0) throw new EndOfStreamException();
            offset += read;
        }
        return bytes;
    }

    private static void WaitFor(Func<bool> condition, string message) =>
        Check(SpinWait.SpinUntil(condition, 3000), message);

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}

namespace Ink_Canvas.Helpers
{
    internal static class LogHelper
    {
        internal enum LogType { Trace, Warning, Error }
        internal static void WriteLogToFile(string message, LogType level) => Console.Error.WriteLine(message);
    }
}
